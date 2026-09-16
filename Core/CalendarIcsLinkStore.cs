using System;
using System.IO;

// The two published-calendar links are credentials: anyone holding the URL can read the whole
// calendar. They therefore never go into settings.ini (plain text, copied around, shown in the
// settings search) — they live DPAPI-protected beside the other secrets this app keeps, and no
// code path outside this file is allowed to print or log them.
internal static class CalendarIcsLinkStore
{
    internal const string GoogleFileName = "calendar-google-ics.bin";
    internal const string MicrosoftFileName = "calendar-microsoft-ics.bin";

    internal static string ResolvePath(CalendarSourceKind source)
    {
        return Path.Combine(
            Logger.DirectoryPath,
            source == CalendarSourceKind.Microsoft ? MicrosoftFileName : GoogleFileName);
    }

    internal static bool IsConfigured(CalendarSourceKind source)
    {
        try
        {
            return File.Exists(ResolvePath(source));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Returns the empty string for "not configured" and for any read failure. Callers surface the
    // error code to the board; nobody logs the returned value.
    internal static string TryRead(CalendarSourceKind source, out string errorCode)
    {
        errorCode = string.Empty;
        string path = ResolvePath(source);
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        string secret;
        bool migrated;
        if (!SecretStore.TryReadOrMigrateSecret(
                path,
                null,
                new Func<string, string>(NormalizeUrl),
                new Func<string, bool>(IsLikelyPlaintextUrl),
                out secret,
                out migrated,
                out errorCode))
        {
            return string.Empty;
        }

        return secret;
    }

    internal static void Write(CalendarSourceKind source, string url)
    {
        string normalized = NormalizeUrl(url);
        if (normalized.Length == 0)
        {
            Clear(source);
            return;
        }

        SecretStore.WriteSecret(ResolvePath(source), normalized);
    }

    internal static void Clear(CalendarSourceKind source)
    {
        SecretStore.DeleteSecretFiles(ResolvePath(source), null);
    }

    internal static string NormalizeUrl(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string text = value.Trim().Trim('"', '\'');
        // Google's own copy button hands out a webcal:// address for the same document; rewriting
        // it is the difference between "paste what the site gave me" and "silently does nothing".
        if (text.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            text = "https://" + text.Substring("webcal://".Length);
        }

        return text;
    }

    // Only https is accepted. An ICS link carries a calendar's entire contents, so http would put
    // it on the wire in the clear, and file:// would turn a settings field into a local file reader.
    internal static bool TryValidate(string url, out string reason)
    {
        reason = string.Empty;
        string normalized = NormalizeUrl(url);
        if (normalized.Length == 0)
        {
            reason = "链接为空";
            return false;
        }

        Uri parsed;
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out parsed))
        {
            reason = "不是有效的绝对地址";
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            reason = "只接受 https:// 或 webcal:// 订阅地址";
            return false;
        }

        if (normalized.Length > 2048)
        {
            reason = "链接长度超过 2048 个字符";
            return false;
        }

        return true;
    }

    private static bool IsLikelyPlaintextUrl(string value)
    {
        return !string.IsNullOrWhiteSpace(value) &&
            value.TrimStart().StartsWith("http", StringComparison.OrdinalIgnoreCase);
    }

    // Safe to log and to show in the settings dialog: host plus a fixed-length tail marker, never
    // the token-bearing path or query.
    internal static string DescribeForDisplay(string url)
    {
        string normalized = NormalizeUrl(url);
        if (normalized.Length == 0)
        {
            return "未配置";
        }

        Uri parsed;
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out parsed))
        {
            return "已保存（格式待校验）";
        }

        return parsed.Host + " · 已保存 " + normalized.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 字符";
    }

    internal static void RunSelfTest()
    {
        string reason;
        if (!string.Equals(
                NormalizeUrl(" webcal://calendar.google.com/calendar/ical/x/basic.ics "),
                "https://calendar.google.com/calendar/ical/x/basic.ics",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Calendar link webcal normalization self-test failed.");
        }

        if (!TryValidate("https://outlook.office365.com/owa/calendar/abc/calendar.ics", out reason) ||
            TryValidate("http://example.com/a.ics", out reason) ||
            TryValidate("file:///C:/a.ics", out reason) ||
            TryValidate(string.Empty, out reason))
        {
            throw new InvalidOperationException("Calendar link scheme validation self-test failed.");
        }

        string described = DescribeForDisplay("https://calendar.google.com/calendar/ical/secret-token-value/basic.ics");
        if (described.IndexOf("secret-token-value", StringComparison.Ordinal) >= 0 ||
            described.IndexOf("calendar.google.com", StringComparison.Ordinal) < 0 ||
            !string.Equals(DescribeForDisplay(string.Empty), "未配置", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Calendar link display must never expose the token segment.");
        }

        Console.WriteLine("Calendar link store: PASS webcal rewrite, https-only validation and token-free display");
    }
}
