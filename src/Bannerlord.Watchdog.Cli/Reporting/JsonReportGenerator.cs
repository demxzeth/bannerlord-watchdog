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
        var filename = $"crash_report_{report.Timestamp:yyyyMMdd_HHmmss}_{report.Id.Substring(0, 8)}.json";
        var fullPath = Path.Combine(outputDir, filename);

        var json = JsonHelper.Serialize(report, indented: true);
        File.WriteAllText(fullPath, json);

        return fullPath;
    }
}
