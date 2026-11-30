using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
#if NET
using System.Runtime.Loader;
#endif

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Executes compiled send_code assemblies without leaking assemblies across calls:
    /// - On .NET 8/10 (Revit 2025-2027), loads each execution inside a collectible AssemblyLoadContext,
    ///   detaches any return object whose type belongs to that dynamic assembly into a JToken so no
    ///   type reference pins the context, and unloads the context in finally.
    /// - On .NET Framework 4.8 (Revit 2022-2024), caches loaded assemblies by source+references hash
    ///   (bounded) so repeated runs of identical code reuse the existing assembly instead of leaking +1 per call.
    /// - Also provides a bounded compiled-bytes cache keyed by source+references hash to avoid recompiling
    ///   identical code on repeated runs.
    /// </summary>
    internal static class SendCodeAssemblyLoader
    {
        private const int MaxCachedByteEntries = 64;
        private const int MaxCachedNet48Assemblies = 128;

        private static readonly object ByteCacheGate = new object();
        private static readonly Dictionary<string, byte[]> CompiledBytesCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private static readonly LinkedList<string> ByteCacheOrder = new LinkedList<string>();

#if !NET
        private static readonly ConcurrentDictionary<string, Assembly> Net48AssemblyCache =
            new ConcurrentDictionary<string, Assembly>(StringComparer.Ordinal);
#endif

        internal static string ComputeCacheKey(string mode, string code, IEnumerable<string> referencePaths, string extraSalt = null)
        {
            using (var sha = SHA256.Create())
            {
                var sb = new StringBuilder();
                sb.Append(mode ?? string.Empty).Append('\0');
                sb.Append(code ?? string.Empty).Append('\0');
                if (!string.IsNullOrEmpty(extraSalt))
                    sb.Append(extraSalt).Append('\0');
                if (referencePaths != null)
                {
                    foreach (var p in referencePaths)
                        sb.Append(p ?? string.Empty).Append('\n');
                }
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                var hex = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                    hex.Append(b.ToString("x2"));
                return hex.ToString();
            }
        }

        internal static bool TryGetCachedBytes(string cacheKey, out byte[] assemblyBytes)
        {
            assemblyBytes = null;
            if (string.IsNullOrEmpty(cacheKey)) return false;
            lock (ByteCacheGate)
            {
                return CompiledBytesCache.TryGetValue(cacheKey, out assemblyBytes);
            }
        }

        internal static void CacheBytes(string cacheKey, byte[] assemblyBytes)
        {
            if (string.IsNullOrEmpty(cacheKey) || assemblyBytes == null || assemblyBytes.Length == 0) return;
            lock (ByteCacheGate)
            {
                if (CompiledBytesCache.ContainsKey(cacheKey))
                {
                    CompiledBytesCache[cacheKey] = assemblyBytes;
                    return;
                }
                if (CompiledBytesCache.Count >= MaxCachedByteEntries && ByteCacheOrder.First != null)
                {
                    var oldest = ByteCacheOrder.First.Value;
                    ByteCacheOrder.RemoveFirst();
                    CompiledBytesCache.Remove(oldest);
                }
                CompiledBytesCache[cacheKey] = assemblyBytes;
                ByteCacheOrder.AddLast(cacheKey);
            }
        }

        internal static object Execute(byte[] assemblyBytes, string cacheKey, Func<Assembly, object> invoker)
        {
#if NET
            return ExecuteCollectible(assemblyBytes, invoker, out _);
#else
            Assembly assembly;
            if (!string.IsNullOrEmpty(cacheKey) && Net48AssemblyCache.TryGetValue(cacheKey, out var cached))
            {
                assembly = cached;
            }
            else
            {
                assembly = Assembly.Load(assemblyBytes);
                if (!string.IsNullOrEmpty(cacheKey) && Net48AssemblyCache.Count < MaxCachedNet48Assemblies)
                    Net48AssemblyCache.TryAdd(cacheKey, assembly);
            }
            return invoker(assembly);
#endif
        }

#if NET
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static object ExecuteCollectible(byte[] assemblyBytes, Func<Assembly, object> invoker, out WeakReference contextRef)
        {
            var hostContext = AssemblyLoadContext.GetLoadContext(typeof(SendCodeAssemblyLoader).Assembly)
                ?? AssemblyLoadContext.Default;
            var alc = new CollectibleScriptLoadContext(hostContext);
            contextRef = new WeakReference(alc, trackResurrection: true);
            try
            {
                Assembly assembly;
                using (var ms = new MemoryStream(assemblyBytes, writable: false))
                {
                    assembly = alc.LoadFromStream(ms);
                }

                var raw = invoker(assembly);
                return DetachFromAssembly(raw, assembly);
            }
            finally
            {
                alc.Unload();
            }
        }

        private sealed class CollectibleScriptLoadContext : AssemblyLoadContext
        {
            private readonly AssemblyLoadContext _hostContext;

            public CollectibleScriptLoadContext(AssemblyLoadContext hostContext)
                : base(name: "RvtMcp.SendCode", isCollectible: true)
            {
                _hostContext = hostContext;
            }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                try
                {
                    return _hostContext.LoadFromAssemblyName(assemblyName);
                }
                catch
                {
                    return null;
                }
            }
        }
#endif

        internal static object DetachFromAssembly(object value, Assembly dynamicAssembly)
        {
            if (value == null || dynamicAssembly == null) return value;
            if (value is McpTaskResult task)
            {
                var detachedValue = DetachPayload(task.Value, dynamicAssembly);
                var detachedDetails = DetachPayload(task.Details, dynamicAssembly);
                if (ReferenceEquals(detachedValue, task.Value) && ReferenceEquals(detachedDetails, task.Details))
                    return task;
                return task.IsPassed
                    ? McpTaskResult.Pass(detachedValue)
                    : McpTaskResult.Fail(task.ErrorCode, task.ErrorMessage, detachedDetails);
            }

            return DetachPayload(value, dynamicAssembly);
        }

        private const int MaxGraphDepth = 16;
        private const int MaxGraphNodes = 10_000;
        private const int MaxScanNodes = 4_000;

        private static object DetachPayload(object obj, Assembly dynamicAssembly)
        {
            if (obj == null) return null;
            var type = obj.GetType();
            if (IsScalarOrSafeLeaf(obj, type))
                return obj;
            int scanBudget = MaxScanNodes;
            if (!ContainsDynamicAssemblyType(obj, dynamicAssembly, new HashSet<object>(ReferenceEqualityComparer.Instance), 0, ref scanBudget))
                return obj;
            // Convert without Newtonsoft.Json's JsonTypeReflector/TypeDescriptor static caches,
            // which permanently pin dynamic Types and prevent collectible ALCs from unloading.
            int nodeCount = 0;
            return ToDetachedJToken(obj, new HashSet<object>(ReferenceEqualityComparer.Instance), 0, ref nodeCount);
        }

        private static bool IsScalarOrSafeLeaf(object obj, Type type)
        {
            return type.IsPrimitive
                || type == typeof(string)
                || type == typeof(decimal)
                || type == typeof(DateTime)
                || type == typeof(DateTimeOffset)
                || type == typeof(Guid)
                || type == typeof(TimeSpan)
                || obj is JToken;
        }

        private static bool IsSealedSafeElementType(Type elementType)
        {
            if (elementType == null) return false;
            return elementType.IsPrimitive
                || elementType == typeof(string)
                || elementType == typeof(decimal)
                || elementType == typeof(DateTime)
                || elementType == typeof(DateTimeOffset)
                || elementType == typeof(Guid)
                || elementType == typeof(TimeSpan);
        }

        private static bool ContainsDynamicAssemblyType(
            object obj,
            Assembly target,
            HashSet<object> visiting,
            int depth,
            ref int remainingBudget)
        {
            if (obj == null || remainingBudget <= 0 || depth > MaxGraphDepth) return false;
            remainingBudget--;

            var type = obj.GetType();
            if (IsScalarOrSafeLeaf(obj, type)) return false;
            if (ReferencesAssembly(type, target)) return true;

            // Fast-path typed collections of primitives/strings (e.g. List<int>, int[], Dictionary<string, int>).
            if (type.IsArray && IsSealedSafeElementType(type.GetElementType())) return false;
            if (type.IsGenericType)
            {
                var args = type.GetGenericArguments();
                bool allSafe = args.Length > 0;
                for (int i = 0; i < args.Length; i++)
                {
                    if (!IsSealedSafeElementType(args[i])) { allSafe = false; break; }
                }
                if (allSafe && (obj is IEnumerable || obj is IDictionary))
                    return false;
            }

            var isRef = !type.IsValueType;
            if (isRef && !visiting.Add(obj)) return false;
            try
            {
                if (obj is IDictionary dict)
                {
                    foreach (DictionaryEntry entry in dict)
                    {
                        if (remainingBudget <= 0) return false;
                        if (ContainsDynamicAssemblyType(entry.Key, target, visiting, depth + 1, ref remainingBudget)) return true;
                        if (ContainsDynamicAssemblyType(entry.Value, target, visiting, depth + 1, ref remainingBudget)) return true;
                    }
                    return false;
                }

                if (obj is IEnumerable seq)
                {
                    foreach (var item in seq)
                    {
                        if (remainingBudget <= 0) return false;
                        if (ContainsDynamicAssemblyType(item, target, visiting, depth + 1, ref remainingBudget)) return true;
                    }
                    return false;
                }

                return false;
            }
            finally
            {
                if (isRef) visiting.Remove(obj);
            }
        }

        private static JToken ToDetachedJToken(object value, HashSet<object> visiting, int depth, ref int nodeCount)
        {
            if (value == null) return JValue.CreateNull();
            if (++nodeCount > MaxGraphNodes || depth > MaxGraphDepth)
                return new JValue("[truncated: object graph limit exceeded]");

            if (value is JToken jt) return jt.DeepClone();
            if (value is string s) return new JValue(s);
            if (value is bool b) return new JValue(b);
            if (value is int i) return new JValue(i);
            if (value is long l) return new JValue(l);
            if (value is double d) return new JValue(d);
            if (value is float f) return new JValue(f);
            if (value is decimal m) return new JValue(m);
            if (value is short sh) return new JValue(sh);
            if (value is byte by) return new JValue(by);
            if (value is sbyte sb) return new JValue(sb);
            if (value is ushort us) return new JValue(us);
            if (value is uint ui) return new JValue(ui);
            if (value is ulong ul) return new JValue(ul);
            if (value is char ch) return new JValue(ch.ToString());
            if (value is DateTime dt) return new JValue(dt);
            if (value is DateTimeOffset dto) return new JValue(dto);
            if (value is Guid g) return new JValue(g);
            if (value is TimeSpan ts) return new JValue(ts);

            var type = value.GetType();
            if (type.IsEnum)
            {
                // Match Newtonsoft.Json default numeric serialization across all Revit years.
                var underlying = Enum.GetUnderlyingType(type);
                return underlying == typeof(ulong)
                    ? new JValue(Convert.ToUInt64(value))
                    : new JValue(Convert.ToInt64(value));
            }

            var isRef = !type.IsValueType;
            if (isRef && !visiting.Add(value)) return JValue.CreateNull();
            try
            {
                if (value is IDictionary dict)
                {
                    var obj = new JObject();
                    foreach (DictionaryEntry entry in dict)
                    {
                        if (nodeCount >= MaxGraphNodes)
                        {
                            obj["__truncated__"] = true;
                            break;
                        }
                        var key = entry.Key?.ToString() ?? string.Empty;
                        obj[key] = ToDetachedJToken(entry.Value, visiting, depth + 1, ref nodeCount);
                    }
                    return obj;
                }

                if (value is IEnumerable seq)
                {
                    var arr = new JArray();
                    foreach (var item in seq)
                    {
                        if (nodeCount >= MaxGraphNodes)
                        {
                            arr.Add(new JValue("[truncated: object graph limit exceeded]"));
                            break;
                        }
                        arr.Add(ToDetachedJToken(item, visiting, depth + 1, ref nodeCount));
                    }
                    return arr;
                }

                var result = new JObject();
                foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!prop.CanRead || prop.GetIndexParameters().Length != 0) continue;
                    if (nodeCount >= MaxGraphNodes)
                    {
                        result["__truncated__"] = true;
                        break;
                    }
                    try { result[prop.Name] = ToDetachedJToken(prop.GetValue(value, null), visiting, depth + 1, ref nodeCount); }
                    catch { }
                }
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (nodeCount >= MaxGraphNodes)
                    {
                        result["__truncated__"] = true;
                        break;
                    }
                    try { result[field.Name] = ToDetachedJToken(field.GetValue(value), visiting, depth + 1, ref nodeCount); }
                    catch { }
                }
                return result;
            }
            finally
            {
                if (isRef) visiting.Remove(value);
            }
        }

        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private static bool ReferencesAssembly(Type type, Assembly target)
        {
            if (type == null) return false;
            if (type.Assembly == target) return true;
            if (type.HasElementType && ReferencesAssembly(type.GetElementType(), target)) return true;
            if (type.IsGenericType)
            {
                foreach (var arg in type.GetGenericArguments())
                {
                    if (ReferencesAssembly(arg, target)) return true;
                }
            }
            return false;
        }
    }
}
