using System;
using System.Globalization;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Regional formats that read or write numbers differently from en-US. vi-VN and es-ES read "2.5" as 25,
/// ru-RU and fr-FR refuse it, ar-SA has its own separators.
/// </summary>
internal static class Cultures
{
    public static TheoryData<string> All => new() { "en-US", "vi-VN", "ru-RU", "es-ES", "fr-FR", "ar-SA" };

    public static T Run<T>(string name, Func<T> action)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(name, useUserOverride: false);
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
