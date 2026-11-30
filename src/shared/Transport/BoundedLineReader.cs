using System.IO;
using System.Text;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Reads one NDJSON line bounded by UTF-8 wire bytes (counting carriage returns so
    /// repeated '\r' bytes cannot hold a reader open indefinitely).
    /// </summary>
    public static class BoundedLineReader
    {
        public static string ReadLine(StreamReader reader, int maxBytes, out bool overflow)
        {
            overflow = false;
            var sb = new StringBuilder();
            int byteCount = 0;
            bool previousWasHighSurrogate = false;

            while (true)
            {
                int ch = reader.Read();
                if (ch == -1) return sb.Length == 0 ? null : sb.ToString();
                if (ch == '\n') return sb.ToString();

                if (ch == '\r')
                {
                    previousWasHighSurrogate = false;
                    byteCount += 1;
                    if (byteCount > maxBytes)
                    {
                        overflow = true;
                        return null;
                    }
                    continue;
                }

                char c = (char)ch;
                int charBytes;
                if (c <= 0x7F)
                {
                    charBytes = 1;
                    previousWasHighSurrogate = false;
                }
                else if (c <= 0x7FF)
                {
                    charBytes = 2;
                    previousWasHighSurrogate = false;
                }
                else if (char.IsHighSurrogate(c))
                {
                    charBytes = 4;
                    previousWasHighSurrogate = true;
                }
                else if (char.IsLowSurrogate(c) && previousWasHighSurrogate)
                {
                    charBytes = 0;
                    previousWasHighSurrogate = false;
                }
                else
                {
                    charBytes = 3;
                    previousWasHighSurrogate = false;
                }

                byteCount += charBytes;
                if (byteCount > maxBytes)
                {
                    overflow = true;
                    return null;
                }

                sb.Append(c);
            }
        }
    }
}
