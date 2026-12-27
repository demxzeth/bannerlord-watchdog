using System;
using System.IO;
using Bannerlord.Watchdog.Shared.Models;
using Bannerlord.Watchdog.Shared.Utils;

namespace Bannerlord.Watchdog.Cli.Reporting;

public static class JsonReportGenerator
{
    public static string Save(CrashReportDto report, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var safeId = SanitizeIdSegment(report.Id, 8);
        var filename = $"crash_report_{report.Timestamp:yyyyMMdd_HHmmss}_{safeId}.json";
        var fullPath = Path.Combine(outputDir, filename);

        var json = JsonHelper.Serialize(report, indented: true);
        File.WriteAllText(fullPath, json);

        return fullPath;
    }

    internal static string SanitizeIdSegment(string? id, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(id))
            return "unknown";

        var chars = new char[Math.Min(id.Length, maxLength)];
        int count = 0;
        foreach (char c in id)
        {
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
            {
                chars[count++] = c;
                if (count == maxLength)
                    break;
            }
        }

        return count > 0 ? new string(chars, 0, count) : "unknown";
    }
}
