using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Bannerlord.Watchdog.Cli.Diagnostics;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.Cli.Reporting;

public static class HtmlReportGenerator
{
    public static string Generate(CrashReportDto report, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var safeId = JsonReportGenerator.SanitizeIdSegment(report.Id, 8);
        var filename = $"crash_report_{report.Timestamp:yyyyMMdd_HHmmss}_{safeId}.html";
        var fullPath = Path.Combine(outputDir, filename);

        var html = BuildHtml(report);
        File.WriteAllText(fullPath, html, Encoding.UTF8);

        return fullPath;
    }

    private static string BuildHtml(CrashReportDto report)
    {
        var explanation = CulpritExplainer.GetFriendlyExplanation(report);
        var recommendation = CulpritExplainer.GetRecommendedAction(report);
        var confidencePercent = Math.Clamp((int)(report.CulpritConfidence * 100), 0, 100);
        var ramMb = report.MemoryUsedBytes / 1024 / 1024;
        var hasCulprit = !string.IsNullOrEmpty(report.CulpritModId);
        var culpritTitle = report.CulpritModName ?? report.CulpritModId ?? "Unidentified / Core engine";
        var displayId = JsonReportGenerator.SanitizeIdSegment(report.Id, 12);
        var activeModsList = report.ActiveMods ?? new List<ModInfoDto>();
        var patchesList = report.OffendingMethodPatches ?? new List<HarmonyPatchDto>();
        var recentLogsList = report.RecentLogs ?? new List<LogMessageDto>();

        // Build 20-segment calibrated confidence bar
        var segSb = new StringBuilder();
        int litSegments = (int)Math.Round(confidencePercent / 5.0);
        string segClass = confidencePercent >= 75 ? "seg-high" : (confidencePercent >= 45 ? "seg-med" : "seg-low");
        for (int i = 0; i < 20; i++)
        {
            segSb.Append(i < litSegments
                ? $"<span class=\"seg {segClass}\"></span>"
                : "<span class=\"seg\"></span>");
        }

        // Classify, deduplicate user mods by Id (a single mod like Harmony/ButterLib ships multiple DLLs), and sort: Culprit -> User Mods -> Official
        var classified = activeModsList
            .Where(m => m != null)
            .Select(m =>
            {
                bool isCulprit = hasCulprit &&
                    (string.Equals(m.Id, report.CulpritModId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(m.Name, report.CulpritModName, StringComparison.OrdinalIgnoreCase));
                bool isOfficial = m.IsOfficial || IsRuntimeFallback(m);
                return (Mod: m, IsCulprit: isCulprit, IsOfficial: isOfficial);
            })
            .ToList();

        var dedupedUserMods = classified
            .Where(x => !x.IsOfficial)
            .GroupBy(x => x.Mod.Id ?? x.Mod.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var primary = g.FirstOrDefault(x => x.IsCulprit);
                if (primary.Mod == null) primary = g.First();
                int dllCount = g.Count();
                string fullTooltipPath = dllCount > 1
                    ? string.Join("\n", g.Select(x => x.Mod.AssemblyPath).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase))
                    : (primary.Mod.AssemblyPath ?? string.Empty);
                string displayPath = dllCount > 1
                    ? $"{ShortenPath(primary.Mod.AssemblyPath)} (+{dllCount - 1} DLLs)"
                    : ShortenPath(primary.Mod.AssemblyPath);
                return (Mod: primary.Mod, DisplayPath: displayPath, FullPath: fullTooltipPath, IsCulprit: g.Any(x => x.IsCulprit), IsOfficial: false, Rank: g.Any(x => x.IsCulprit) ? 0 : 1);
            });

        var officialMods = classified
            .Where(x => x.IsOfficial)
            .Select(x => (Mod: x.Mod, DisplayPath: ShortenPath(x.Mod.AssemblyPath), FullPath: x.Mod.AssemblyPath ?? string.Empty, IsCulprit: x.IsCulprit, IsOfficial: true, Rank: 2));

        var sortedMods = dedupedUserMods
            .Concat(officialMods)
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int userModCount = sortedMods.Count(x => !x.IsOfficial);
        int officialCount = sortedMods.Count(x => x.IsOfficial);

        // Parse stack trace into structured frames
        var parsedFramesHtml = BuildParsedStackHtml(report.StackTrace, report.CulpritModId, report.CulpritModName);

        // Build Discord/Nexus markdown summary with real newlines
        var discordMd = $"**Bannerlord Watchdog — Crash Report**\n" +
                        $"- **Culprit:** `{culpritTitle}` ({confidencePercent}% confidence)\n" +
                        $"- **Exception:** `{report.ExceptionType}`\n" +
                        $"- **Message:** {report.Message}\n" +
                        $"- **Phase:** `{report.PhaseAtCrash}` | **Game:** `{report.GameVersion ?? "PC"}` | **Memory:** `{ramMb} MB`\n" +
                        $"- **Reason:** {report.CulpritReason ?? explanation}";

        // Build Harmony rows
        string harmonyContent;
        if (patchesList.Count == 0)
        {
            harmonyContent = @"
                <div class=""empty-state"">
                    <p class=""empty-title"">No Harmony patches on the failing method</p>
                    <p class=""empty-desc"">The exception did not pass through a patched engine method. Check the Call Stack tab for the direct source frame.</p>
                </div>";
        }
        else
        {
            var rows = string.Join("\n", patchesList.Select(p =>
            {
                var kindCls = p.Kind == PatchKind.Transpiler ? "tag-danger" : "tag-neutral";
                return $@"<tr>
                    <td><span class=""tag {kindCls}"">{WebUtility.HtmlEncode(p.Kind.ToString())}</span></td>
                    <td class=""cell-primary"">{WebUtility.HtmlEncode(p.OwnerMod)}</td>
                    <td class=""cell-mono"">{WebUtility.HtmlEncode(p.DeclaringType)}.{WebUtility.HtmlEncode(p.MethodName)}</td>
                    <td class=""cell-num"">{p.Priority}</td>
                </tr>";
            }));

            harmonyContent = $@"
                <div class=""panel-subhead"">
                    <span>Failing method</span>
                    <span class=""mono-inline"">{WebUtility.HtmlEncode(report.OffendingMethod ?? "N/A")}</span>
                </div>
                <div class=""table-wrap"">
                    <table>
                        <thead>
                            <tr>
                                <th style=""width: 120px;"">Type</th>
                                <th style=""width: 240px;"">Owner mod</th>
                                <th>Patch method</th>
                                <th style=""width: 96px; text-align: right;"">Priority</th>
                            </tr>
                        </thead>
                        <tbody>{rows}</tbody>
                    </table>
                </div>";
        }

        // Build Active Mods rows
        var modRows = string.Join("\n", sortedMods.Select(item =>
        {
            var m = item.Mod;
            string group = item.IsOfficial ? "official" : "mod";
            string rowCls = item.IsCulprit ? " class=\"row-culprit\"" : "";
            string badge = item.IsCulprit
                ? "<span class=\"tag tag-danger\">Culprit</span>"
                : (item.IsOfficial
                    ? "<span class=\"tag tag-muted\">Official</span>"
                    : "<span class=\"tag tag-neutral\">Mod</span>");

            return $@"<tr{rowCls} data-group=""{group}"">
                <td class=""cell-primary"">{WebUtility.HtmlEncode(m.Name)}</td>
                <td class=""cell-mono cell-secondary"">{WebUtility.HtmlEncode(m.Id)}</td>
                <td class=""cell-mono cell-num"">{WebUtility.HtmlEncode(m.Version)}</td>
                <td>{badge}</td>
                <td class=""cell-path"" title=""{WebUtility.HtmlEncode(item.FullPath)}"">{WebUtility.HtmlEncode(item.DisplayPath)}</td>
            </tr>";
        }));

        // Build Tail Logs rows
        string logsHtml;
        if (recentLogsList.Count == 0)
        {
            logsHtml = @"<div class=""empty-state""><p class=""empty-title"">No tail logs recorded</p><p class=""empty-desc"">No engine or asset loader messages were buffered prior to termination.</p></div>";
        }
        else
        {
            var logRows = string.Join("\n", recentLogsList.Select(l =>
            {
                string lvlCls = l.Level >= LogLevel.Error ? "log-error" : (l.Level == LogLevel.Warning ? "log-warn" : (l.Level <= LogLevel.Debug ? "log-debug" : "log-info"));
                string lvlName = l.Level.ToString().ToLowerInvariant();
                return $@"<div class=""log-row {lvlCls}"" data-level=""{lvlName}"">
                    <span class=""log-time"">{l.Timestamp:HH:mm:ss.fff}</span>
                    <span class=""log-lvl"">{l.Level}</span>
                    <span class=""log-src"">{WebUtility.HtmlEncode(l.Source)}</span>
                    <span class=""log-msg"">{WebUtility.HtmlEncode(l.Message)}</span>
                </div>";
            }));
            logsHtml = $@"<div class=""log-stream"" id=""log-stream"">{logRows}</div>";
        }

        string defaultModFilter = userModCount > 0 ? "mod" : "all";

        return $@"<!DOCTYPE html>
<html lang=""en"">
<head>
    <meta charset=""UTF-8"">
    <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"">
    <title>Bannerlord Watchdog — {WebUtility.HtmlEncode(culpritTitle)}</title>
    <style>
        :root {{
            --bg-deep: #0f0f10;
            --bg-page: #141415;
            --bg-card: #19191b;
            --bg-raised: #232325;
            --hairline: rgba(237, 237, 237, 0.08);
            --hairline-strong: rgba(237, 237, 237, 0.14);
            --text-primary: #ededed;
            --text-secondary: #a1a1a6;
            --text-muted: #7a7a82;
            --negative: #e5484d;
            --negative-soft: rgba(229, 72, 77, 0.12);
            --negative-border: rgba(229, 72, 77, 0.28);
            --positive: #4cc38a;
            --warn: #d99b38;
            --font-sans: 'Inter', -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif;
            --font-mono: 'JetBrains Mono', 'Cascadia Code', 'Consolas', monospace;
            --ease: cubic-bezier(0.22, 1, 0.36, 1);
        }}

        * {{ box-sizing: border-box; margin: 0; padding: 0; }}

        body {{
            background-color: var(--bg-page);
            color: var(--text-primary);
            font-family: var(--font-sans);
            font-size: 14px;
            line-height: 1.5;
            -webkit-font-smoothing: antialiased;
            padding: 28px 32px 64px;
        }}

        .shell {{
            max-width: 1320px;
            margin: 0 auto;
        }}

        /* Top Bar */
        .topbar {{
            display: flex;
            align-items: center;
            justify-content: space-between;
            gap: 16px;
            flex-wrap: wrap;
            padding-bottom: 20px;
            border-bottom: 1px solid var(--hairline);
            margin-bottom: 24px;
        }}

        .brand {{
            display: flex;
            flex-direction: column;
            gap: 4px;
        }}

        .brand-row {{
            display: flex;
            align-items: center;
            gap: 12px;
        }}

        .brand-mark {{
            width: 24px;
            height: 24px;
            border-radius: 6px;
            background: var(--bg-raised);
            border: 1px solid var(--hairline-strong);
            display: inline-flex;
            align-items: center;
            justify-content: center;
            color: var(--text-primary);
        }}

        .brand-title {{
            font-size: 17px;
            font-weight: 500;
            letter-spacing: -0.01em;
            color: var(--text-primary);
        }}

        .meta-line {{
            display: flex;
            align-items: center;
            flex-wrap: wrap;
            gap: 8px;
            font-size: 12px;
            font-family: var(--font-mono);
            font-variant-numeric: tabular-nums;
            color: var(--text-muted);
        }}

        .meta-sep {{ color: rgba(237, 237, 237, 0.18); }}

        .actions {{
            display: flex;
            align-items: center;
            gap: 8px;
        }}

        .btn {{
            height: 36px;
            padding: 0 14px;
            border-radius: 8px;
            font-family: var(--font-sans);
            font-size: 13px;
            font-weight: 500;
            display: inline-flex;
            align-items: center;
            gap: 8px;
            cursor: pointer;
            border: 1px solid var(--hairline-strong);
            background: var(--bg-raised);
            color: var(--text-primary);
            box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.06);
            transition: background-color 140ms var(--ease), border-color 140ms var(--ease), transform 120ms var(--ease);
        }}

        .btn:hover {{
            background: #2b2b2e;
            border-color: rgba(237, 237, 237, 0.22);
        }}

        .btn:active {{ transform: scale(0.98); }}

        .btn:focus-visible {{
            outline: 2px solid var(--text-primary);
            outline-offset: 2px;
        }}

        .btn-primary {{
            background: var(--text-primary);
            color: var(--bg-deep);
            border-color: var(--text-primary);
            box-shadow: none;
        }}

        .btn-primary:hover {{
            background: #ffffff;
            border-color: #ffffff;
        }}

        .btn svg {{
            width: 16px;
            height: 16px;
            stroke-width: 1.5;
            flex-shrink: 0;
        }}

        /* Tags & Status */
        .tag {{
            display: inline-flex;
            align-items: center;
            gap: 6px;
            height: 22px;
            padding: 0 8px;
            border-radius: 6px;
            font-size: 12px;
            font-weight: 500;
            line-height: 1;
            white-space: nowrap;
        }}

        .tag-danger {{
            background: var(--negative-soft);
            color: var(--negative);
            border: 1px solid var(--negative-border);
        }}

        .tag-neutral {{
            background: var(--bg-raised);
            color: var(--text-primary);
            border: 1px solid var(--hairline-strong);
        }}

        .tag-muted {{
            background: transparent;
            color: var(--text-muted);
            border: 1px solid var(--hairline);
        }}

        .dot-live {{
            width: 6px;
            height: 6px;
            border-radius: 50%;
            background: var(--negative);
            display: inline-block;
        }}

        /* Verdict Panel (Asymmetric Split Moment) */
        .verdict {{
            background: var(--bg-card);
            border: 1px solid var(--hairline);
            border-radius: 16px;
            display: grid;
            grid-template-columns: minmax(0, 1.65fr) minmax(280px, 1fr);
            overflow: hidden;
            margin-bottom: 24px;
        }}

        .verdict-main {{
            padding: 24px;
            border-right: 1px solid var(--hairline);
            display: flex;
            flex-direction: column;
            gap: 16px;
        }}

        .verdict-kicker {{
            display: flex;
            align-items: center;
            gap: 8px;
            font-size: 12px;
            font-weight: 500;
            color: var(--text-muted);
        }}

        .verdict-title {{
            font-size: 28px;
            font-weight: 500;
            line-height: 1.15;
            letter-spacing: -0.02em;
            color: var(--text-primary);
            word-break: break-word;
        }}

        .verdict-title.is-culprit {{
            color: var(--text-primary);
        }}

        .verdict-sub {{
            font-family: var(--font-mono);
            font-size: 12px;
            color: var(--negative);
            margin-top: -8px;
        }}

        .verdict-detail {{
            display: flex;
            flex-direction: column;
            gap: 12px;
            padding-top: 12px;
            border-top: 1px solid var(--hairline);
        }}

        .detail-row {{
            display: grid;
            grid-template-columns: 112px minmax(0, 1fr);
            gap: 12px;
            font-size: 13px;
            line-height: 1.5;
        }}

        .detail-label {{
            color: var(--text-muted);
            font-weight: 400;
        }}

        .detail-value {{
            color: var(--text-secondary);
            word-break: break-word;
        }}

        .detail-value.is-rec {{
            color: var(--text-primary);
        }}

        /* Telemetry Rail */
        .verdict-rail {{
            padding: 24px;
            background: var(--bg-deep);
            display: flex;
            flex-direction: column;
            justify-content: space-between;
            gap: 20px;
        }}

        .confidence-block {{
            display: flex;
            flex-direction: column;
            gap: 8px;
        }}

        .stat-top {{
            display: flex;
            align-items: baseline;
            justify-content: space-between;
        }}

        .stat-label {{
            font-size: 12px;
            color: var(--text-muted);
        }}

        .stat-figure {{
            font-size: 28px;
            font-weight: 500;
            line-height: 1;
            font-family: var(--font-mono);
            font-variant-numeric: tabular-nums;
            color: var(--text-primary);
        }}

        .seg-meter {{
            display: grid;
            grid-template-columns: repeat(20, 1fr);
            gap: 3px;
            margin-top: 4px;
        }}

        .seg {{
            height: 8px;
            border-radius: 2px;
            background: var(--bg-raised);
        }}

        .seg-high {{ background: var(--negative); }}
        .seg-med {{ background: var(--warn); }}
        .seg-low {{ background: var(--text-secondary); }}

        .rail-stats {{
            display: grid;
            grid-template-columns: 1fr 1fr;
            gap: 16px;
            padding-top: 16px;
            border-top: 1px solid var(--hairline);
        }}

        .rail-item {{
            display: flex;
            flex-direction: column;
            gap: 4px;
        }}

        .rail-val {{
            font-size: 14px;
            font-weight: 500;
            font-family: var(--font-mono);
            font-variant-numeric: tabular-nums;
            color: var(--text-primary);
        }}

        /* Navigation Tabs */
        .tabs-bar {{
            display: flex;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
            border-bottom: 1px solid var(--hairline);
            margin-bottom: 20px;
            flex-wrap: wrap;
        }}

        .tabs {{
            display: flex;
            align-items: center;
            gap: 4px;
        }}

        .tab-btn {{
            height: 40px;
            padding: 0 14px;
            background: transparent;
            border: none;
            border-bottom: 2px solid transparent;
            color: var(--text-muted);
            font-family: var(--font-sans);
            font-size: 14px;
            font-weight: 500;
            display: inline-flex;
            align-items: center;
            gap: 8px;
            cursor: pointer;
            margin-bottom: -1px;
            transition: color 140ms var(--ease), border-color 140ms var(--ease);
        }}

        .tab-btn:hover {{ color: var(--text-primary); }}

        .tab-btn.active {{
            color: var(--text-primary);
            border-bottom-color: var(--text-primary);
        }}

        .tab-count {{
            font-family: var(--font-mono);
            font-variant-numeric: tabular-nums;
            font-size: 12px;
            color: var(--text-muted);
        }}

        .tab-btn.active .tab-count {{ color: var(--text-secondary); }}

        /* Tab Content Panels */
        .panel {{
            display: none;
            background: var(--bg-card);
            border: 1px solid var(--hairline);
            border-radius: 16px;
            padding: 20px 24px;
        }}

        .panel.active {{ display: block; }}

        .panel-header {{
            display: flex;
            align-items: center;
            justify-content: space-between;
            gap: 16px;
            flex-wrap: wrap;
            margin-bottom: 16px;
        }}

        .panel-title-group {{
            display: flex;
            flex-direction: column;
            gap: 4px;
        }}

        .panel-title {{
            font-size: 15px;
            font-weight: 500;
            color: var(--text-primary);
        }}

        .panel-subtitle {{
            font-size: 13px;
            color: var(--negative);
            font-family: var(--font-mono);
        }}

        .panel-subhead {{
            display: flex;
            align-items: center;
            gap: 12px;
            margin-bottom: 16px;
            font-size: 13px;
            color: var(--text-muted);
        }}

        .mono-inline {{
            font-family: var(--font-mono);
            color: var(--text-primary);
            background: var(--bg-deep);
            border: 1px solid var(--hairline);
            padding: 2px 8px;
            border-radius: 6px;
            font-size: 12px;
        }}

        /* Segmented Control */
        .seg-group {{
            display: inline-flex;
            padding: 3px;
            background: var(--bg-deep);
            border: 1px solid var(--hairline);
            border-radius: 8px;
            gap: 2px;
        }}

        .seg-btn {{
            height: 28px;
            padding: 0 12px;
            border-radius: 6px;
            border: none;
            background: transparent;
            color: var(--text-muted);
            font-family: var(--font-sans);
            font-size: 12px;
            font-weight: 500;
            cursor: pointer;
            transition: background-color 140ms var(--ease), color 140ms var(--ease);
        }}

        .seg-btn:hover {{ color: var(--text-primary); }}

        .seg-btn.active {{
            background: var(--bg-raised);
            color: var(--text-primary);
            box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.08);
        }}

        /* Call Stack Inspector (Fixes the broken <pre><code> overlap) */
        .stack-frames {{
            border: 1px solid var(--hairline);
            border-radius: 10px;
            background: var(--bg-deep);
            overflow: hidden;
        }}

        .frame-row {{
            display: grid;
            grid-template-columns: 36px 88px minmax(0, 1fr);
            gap: 12px;
            align-items: baseline;
            padding: 10px 16px;
            border-bottom: 1px solid var(--hairline);
            font-family: var(--font-mono);
            font-size: 12.5px;
            line-height: 1.5;
        }}

        .frame-row:last-child {{ border-bottom: none; }}

        .frame-idx {{
            color: var(--text-muted);
            font-variant-numeric: tabular-nums;
            text-align: right;
            font-size: 11px;
        }}

        .frame-origin {{
            font-size: 11px;
            font-weight: 500;
        }}

        .frame-code {{
            color: var(--text-secondary);
            word-break: break-word;
        }}

        .frame-row.is-culprit {{
            background: var(--negative-soft);
        }}

        .frame-row.is-culprit .frame-origin {{ color: var(--negative); }}
        .frame-row.is-culprit .frame-code {{ color: var(--text-primary); }}

        .frame-row.is-mod .frame-origin {{ color: var(--text-primary); }}
        .frame-row.is-mod .frame-code {{ color: var(--text-primary); }}

        .frame-row.is-system .frame-origin {{ color: var(--text-muted); }}
        .frame-row.is-system .frame-code {{ color: var(--text-muted); }}

        .raw-stack {{
            display: none;
            background: var(--bg-deep);
            border: 1px solid var(--hairline);
            border-radius: 10px;
            padding: 16px;
            overflow-x: auto;
            font-family: var(--font-mono);
            font-size: 12.5px;
            line-height: 1.65;
            color: var(--text-secondary);
            white-space: pre-wrap;
            word-break: break-word;
        }}

        .raw-stack code {{
            display: block;
            background: transparent;
            border: none;
            padding: 0;
            font: inherit;
            color: inherit;
        }}

        /* Controls & Tables */
        .toolbar {{
            display: flex;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
            flex-wrap: wrap;
            margin-bottom: 16px;
        }}

        .search-wrap {{
            position: relative;
            width: 300px;
            max-width: 100%;
        }}

        .search-wrap svg {{
            position: absolute;
            left: 12px;
            top: 50%;
            transform: translateY(-50%);
            width: 15px;
            height: 15px;
            color: var(--text-muted);
            pointer-events: none;
        }}

        .search-input {{
            width: 100%;
            height: 36px;
            padding: 0 12px 0 36px;
            background: var(--bg-deep);
            border: 1px solid var(--hairline-strong);
            border-radius: 8px;
            color: var(--text-primary);
            font-family: var(--font-sans);
            font-size: 13px;
            transition: border-color 140ms var(--ease);
        }}

        .search-input::placeholder {{ color: var(--text-muted); }}
        .search-input:focus {{ outline: none; border-color: rgba(237, 237, 237, 0.35); }}

        .table-wrap {{
            width: 100%;
            overflow-x: auto;
            border: 1px solid var(--hairline);
            border-radius: 10px;
            background: var(--bg-deep);
        }}

        table {{
            width: 100%;
            border-collapse: collapse;
            table-layout: fixed;
        }}

        th, td {{
            padding: 10px 14px;
            text-align: left;
            border-bottom: 1px solid var(--hairline);
            font-size: 13px;
            vertical-align: middle;
        }}

        tbody tr:last-child td {{ border-bottom: none; }}

        th {{
            height: 36px;
            background: var(--bg-card);
            color: var(--text-muted);
            font-weight: 500;
            font-size: 12px;
        }}

        tbody tr {{
            transition: background-color 120ms var(--ease);
        }}

        tbody tr:hover {{ background: rgba(237, 237, 237, 0.03); }}

        tr.row-culprit {{
            background: var(--negative-soft);
        }}

        tr.row-culprit:hover {{
            background: rgba(229, 72, 77, 0.16);
        }}

        .cell-primary {{
            color: var(--text-primary);
            font-weight: 500;
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }}

        .cell-secondary {{ color: var(--text-secondary); }}

        .cell-mono {{
            font-family: var(--font-mono);
            font-size: 12px;
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }}

        .cell-num {{
            font-variant-numeric: tabular-nums;
            text-align: right;
            color: var(--text-secondary);
        }}

        .cell-path {{
            font-family: var(--font-mono);
            font-size: 12px;
            color: var(--text-muted);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }}

        /* Tail Logs Stream */
        .log-stream {{
            max-height: 540px;
            overflow-y: auto;
            background: var(--bg-deep);
            border: 1px solid var(--hairline);
            border-radius: 10px;
            font-family: var(--font-mono);
            font-size: 12px;
        }}

        .log-row {{
            display: grid;
            grid-template-columns: 88px 64px 104px minmax(0, 1fr);
            gap: 12px;
            padding: 7px 14px;
            border-bottom: 1px solid rgba(237, 237, 237, 0.04);
            line-height: 1.45;
        }}

        .log-row:last-child {{ border-bottom: none; }}
        .log-time {{ color: var(--text-muted); font-variant-numeric: tabular-nums; }}
        .log-lvl {{ font-weight: 500; }}
        .log-src {{ color: var(--text-muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }}
        .log-msg {{ color: var(--text-secondary); word-break: break-word; }}

        .log-error {{ background: var(--negative-soft); }}
        .log-error .log-lvl {{ color: var(--negative); }}
        .log-error .log-msg {{ color: var(--text-primary); }}

        .log-warn .log-lvl {{ color: var(--warn); }}
        .log-warn .log-msg {{ color: var(--text-primary); }}

        .log-info .log-lvl {{ color: var(--text-secondary); }}
        .log-debug .log-lvl, .log-debug .log-msg {{ color: var(--text-muted); }}

        .empty-state {{
            padding: 40px 20px;
            text-align: center;
            border: 1px dashed var(--hairline-strong);
            border-radius: 10px;
        }}

        .empty-title {{ font-size: 14px; font-weight: 500; color: var(--text-primary); margin-bottom: 4px; }}
        .empty-desc {{ font-size: 13px; color: var(--text-muted); }}

        .kbd {{
            display: inline-flex;
            align-items: center;
            justify-content: center;
            min-width: 20px;
            height: 20px;
            padding: 0 5px;
            border-radius: 4px;
            background: var(--bg-raised);
            border: 1px solid var(--hairline-strong);
            font-family: var(--font-mono);
            font-size: 11px;
            color: var(--text-secondary);
        }}

        @media (max-width: 900px) {{
            body {{ padding: 16px; }}
            .verdict {{ grid-template-columns: 1fr; }}
            .verdict-main {{ border-right: none; border-bottom: 1px solid var(--hairline); }}
            .detail-row {{ grid-template-columns: 1fr; gap: 2px; }}
            .log-row {{ grid-template-columns: 76px 56px minmax(0, 1fr); }}
            .log-src {{ display: none; }}
        }}

        @media print {{
            body {{ background: #fff; color: #111; padding: 0; }}
            .actions, .toolbar, .seg-group {{ display: none !important; }}
            .panel {{ display: block !important; break-inside: avoid; margin-bottom: 16px; border-color: #ddd; }}
        }}
    </style>
</head>
<body>
    <div class=""shell"">
        <header class=""topbar"">
            <div class=""brand"">
                <div class=""brand-row"">
                    <span class=""brand-mark"" aria-hidden=""true"">
                        <svg viewBox=""0 0 24 24"" width=""14"" height=""14"" fill=""none"" stroke=""currentColor"" stroke-width=""1.75"" stroke-linecap=""round"" stroke-linejoin=""round"">
                            <path d=""M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z""/>
                        </svg>
                    </span>
                    <span class=""brand-title"">Bannerlord Watchdog</span>
                    <span class=""tag tag-danger""><span class=""dot-live""></span>Crash report</span>
                </div>
                <div class=""meta-line"">
                    <span>{report.Timestamp:yyyy-MM-dd HH:mm:ss} UTC</span>
                    <span class=""meta-sep"">/</span>
                    <span>Game {WebUtility.HtmlEncode(report.GameVersion ?? "PC")}</span>
                    <span class=""meta-sep"">/</span>
                    <span>ID {WebUtility.HtmlEncode(displayId)}</span>
                </div>
            </div>
            <div class=""actions"">
                <button class=""btn btn-primary"" onclick=""copyDiscordSummary(this)"">
                    <svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-linecap=""round"" stroke-linejoin=""round""><rect x=""9"" y=""9"" width=""13"" height=""13"" rx=""2""/><path d=""M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1""/></svg>
                    <span>Copy Markdown</span>
                </button>
                <button class=""btn"" onclick=""copyStack(this)"">
                    <svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-linecap=""round"" stroke-linejoin=""round""><polyline points=""16 18 22 12 16 6""/><polyline points=""8 6 2 12 8 18""/></svg>
                    <span>Copy stack</span>
                </button>
                <button class=""btn"" onclick=""window.print()"">
                    <svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-linecap=""round"" stroke-linejoin=""round""><polyline points=""6 9 6 2 18 2 18 9""/><path d=""M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2""/><rect x=""6"" y=""14"" width=""12"" height=""8""/></svg>
                    <span>Print</span>
                </button>
            </div>
        </header>

        <section class=""verdict"">
            <div class=""verdict-main"">
                <div class=""verdict-kicker"">
                    <span class=""dot-live""></span>
                    <span>Culprit verdict</span>
                </div>
                <h1 class=""verdict-title{(hasCulprit ? " is-culprit" : "")}"">{WebUtility.HtmlEncode(culpritTitle)}</h1>
                <div class=""verdict-sub"">{WebUtility.HtmlEncode(report.ExceptionType)} — {WebUtility.HtmlEncode(report.Message)}</div>

                <div class=""verdict-detail"">
                    <div class=""detail-row"">
                        <span class=""detail-label"">Reason</span>
                        <span class=""detail-value"">{WebUtility.HtmlEncode(report.CulpritReason ?? explanation)}</span>
                    </div>
                    <div class=""detail-row"">
                        <span class=""detail-label"">Next step</span>
                        <span class=""detail-value is-rec"">{WebUtility.HtmlEncode(recommendation)}</span>
                    </div>
                </div>
            </div>

            <aside class=""verdict-rail"">
                <div class=""confidence-block"">
                    <div class=""stat-top"">
                        <span class=""stat-label"">Detection confidence</span>
                        <span class=""stat-figure"">{confidencePercent}%</span>
                    </div>
                    <div class=""seg-meter"" aria-label=""Confidence {confidencePercent}%"">{segSb}</div>
                </div>

                <div class=""rail-stats"">
                    <div class=""rail-item"">
                        <span class=""stat-label"">Game phase</span>
                        <span class=""rail-val"">{report.PhaseAtCrash}</span>
                    </div>
                    <div class=""rail-item"">
                        <span class=""stat-label"">Memory used</span>
                        <span class=""rail-val"">{ramMb} MB</span>
                    </div>
                    <div class=""rail-item"">
                        <span class=""stat-label"">User mods</span>
                        <span class=""rail-val"">{userModCount}</span>
                    </div>
                    <div class=""rail-item"">
                        <span class=""stat-label"">Harmony patches</span>
                        <span class=""rail-val"">{patchesList.Count}</span>
                    </div>
                </div>
            </aside>
        </section>

        <nav class=""tabs-bar"" aria-label=""Crash report sections"">
            <div class=""tabs"">
                <button class=""tab-btn active"" onclick=""openTab(event, 'tab-stack')"">
                    Call stack
                </button>
                <button class=""tab-btn"" onclick=""openTab(event, 'tab-harmony')"">
                    Harmony patches <span class=""tab-count"">{patchesList.Count}</span>
                </button>
                <button class=""tab-btn"" onclick=""openTab(event, 'tab-mods')"">
                    Loaded modules <span class=""tab-count"">{userModCount} mods / {sortedMods.Count}</span>
                </button>
                <button class=""tab-btn"" onclick=""openTab(event, 'tab-logs')"">
                    Engine logs <span class=""tab-count"">{recentLogsList.Count}</span>
                </button>
            </div>
            <div class=""meta-line"">
                <span>Press</span> <span class=""kbd"">1</span><span class=""kbd"">2</span><span class=""kbd"">3</span><span class=""kbd"">4</span> <span>to switch tabs</span>
            </div>
        </nav>

        <section id=""tab-stack"" class=""panel active"">
            <div class=""panel-header"">
                <div class=""panel-title-group"">
                    <h2 class=""panel-title"">{WebUtility.HtmlEncode(report.ExceptionType)}</h2>
                    <span class=""panel-subtitle"">{WebUtility.HtmlEncode(report.Message)}</span>
                </div>
                <div class=""seg-group"" role=""group"" aria-label=""Stack trace view"">
                    <button class=""seg-btn active"" onclick=""setStackView('parsed', this)"">Frames</button>
                    <button class=""seg-btn"" onclick=""setStackView('raw', this)"">Raw</button>
                </div>
            </div>

            <div id=""stack-parsed"" class=""stack-frames"">{parsedFramesHtml}</div>
            <pre id=""stack-raw"" class=""raw-stack""><code id=""stack-code"">{WebUtility.HtmlEncode(report.StackTrace ?? "Call stack unavailable.")}</code></pre>
        </section>

        <section id=""tab-harmony"" class=""panel"">
            <div class=""panel-header"">
                <h2 class=""panel-title"">Harmony patches on failing method</h2>
            </div>
            {harmonyContent}
        </section>

        <section id=""tab-mods"" class=""panel"">
            <div class=""toolbar"">
                <div class=""search-wrap"">
                    <svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-width=""1.5"" stroke-linecap=""round"" stroke-linejoin=""round""><circle cx=""11"" cy=""11"" r=""8""/><line x1=""21"" y1=""21"" x2=""16.65"" y2=""16.65""/></svg>
                    <input class=""search-input"" id=""mod-search"" type=""text"" placeholder=""Filter modules"" oninput=""applyModFilters()"" />
                </div>
                <div class=""seg-group"" role=""group"" aria-label=""Filter modules by category"">
                    <button class=""seg-btn{(defaultModFilter == "mod" ? " active" : "")}"" data-modfilter=""mod"" onclick=""setModGroup('mod', this)"">User mods ({userModCount})</button>
                    <button class=""seg-btn{(defaultModFilter == "all" ? " active" : "")}"" data-modfilter=""all"" onclick=""setModGroup('all', this)"">All ({sortedMods.Count})</button>
                    <button class=""seg-btn"" data-modfilter=""official"" onclick=""setModGroup('official', this)"">Official &amp; runtime ({officialCount})</button>
                </div>
            </div>
            <div class=""table-wrap"">
                <table id=""mods-table"">
                    <thead>
                        <tr>
                            <th style=""width: 24%;"">Module</th>
                            <th style=""width: 22%;"">ID</th>
                            <th style=""width: 11%; text-align: right;"">Version</th>
                            <th style=""width: 11%;"">Category</th>
                            <th style=""width: 32%;"">Location</th>
                        </tr>
                    </thead>
                    <tbody>
                        {modRows}
                    </tbody>
                </table>
            </div>
        </section>

        <section id=""tab-logs"" class=""panel"">
            <div class=""toolbar"">
                <div class=""search-wrap"">
                    <svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-width=""1.5"" stroke-linecap=""round"" stroke-linejoin=""round""><circle cx=""11"" cy=""11"" r=""8""/><line x1=""21"" y1=""21"" x2=""16.65"" y2=""16.65""/></svg>
                    <input class=""search-input"" id=""log-search"" type=""text"" placeholder=""Filter logs"" oninput=""applyLogFilters()"" />
                </div>
                <div class=""seg-group"" role=""group"" aria-label=""Filter logs by severity"">
                    <button class=""seg-btn active"" onclick=""setLogLevel('all', this)"">All</button>
                    <button class=""seg-btn"" onclick=""setLogLevel('error', this)"">Errors</button>
                    <button class=""seg-btn"" onclick=""setLogLevel('asset', this)"">XML / Assets</button>
                </div>
            </div>
            {logsHtml}
        </section>
    </div>

    <textarea id=""discord-md"" style=""display:none;"">{WebUtility.HtmlEncode(discordMd)}</textarea>
    <script>
        let currentModGroup = '{defaultModFilter}';
        let currentLogLevel = 'all';

        function openTab(evt, tabId) {{
            document.querySelectorAll('.tab-btn').forEach(b => b.classList.remove('active'));
            document.querySelectorAll('.panel').forEach(p => p.classList.remove('active'));
            evt.currentTarget.classList.add('active');
            document.getElementById(tabId).classList.add('active');
        }}

        function setStackView(mode, btn) {{
            btn.parentElement.querySelectorAll('.seg-btn').forEach(b => b.classList.remove('active'));
            btn.classList.add('active');
            document.getElementById('stack-parsed').style.display = mode === 'parsed' ? 'block' : 'none';
            document.getElementById('stack-raw').style.display = mode === 'raw' ? 'block' : 'none';
        }}

        function setModGroup(group, btn) {{
            currentModGroup = group;
            btn.parentElement.querySelectorAll('.seg-btn').forEach(b => b.classList.remove('active'));
            btn.classList.add('active');
            applyModFilters();
        }}

        function applyModFilters() {{
            const q = (document.getElementById('mod-search')?.value || '').toLowerCase();
            document.querySelectorAll('#mods-table tbody tr').forEach(tr => {{
                const grp = tr.getAttribute('data-group');
                const grpMatch = currentModGroup === 'all' || grp === currentModGroup;
                const txtMatch = !q || tr.innerText.toLowerCase().includes(q);
                tr.style.display = (grpMatch && txtMatch) ? '' : 'none';
            }});
        }}

        function setLogLevel(level, btn) {{
            currentLogLevel = level;
            btn.parentElement.querySelectorAll('.seg-btn').forEach(b => b.classList.remove('active'));
            btn.classList.add('active');
            applyLogFilters();
        }}

        function applyLogFilters() {{
            const q = (document.getElementById('log-search')?.value || '').toLowerCase();
            document.querySelectorAll('#log-stream .log-row').forEach(row => {{
                const lvl = row.getAttribute('data-level');
                const txt = row.innerText.toLowerCase();
                let lvlMatch = true;
                if (currentLogLevel === 'error') lvlMatch = (lvl === 'error' || lvl === 'crash' || lvl === 'warning');
                else if (currentLogLevel === 'asset') lvlMatch = txt.includes('assetloader') || txt.includes('.xml');
                const txtMatch = !q || txt.includes(q);
                row.style.display = (lvlMatch && txtMatch) ? '' : 'none';
            }});
        }}

        function copyText(text, btn) {{
            const label = btn.querySelector('span');
            const flash = () => {{
                const orig = label.innerText;
                label.innerText = 'Copied';
                setTimeout(() => label.innerText = orig, 1400);
            }};
            if (navigator.clipboard && navigator.clipboard.writeText) {{
                navigator.clipboard.writeText(text).then(flash).catch(() => fallbackCopy(text, flash));
            }} else {{
                fallbackCopy(text, flash);
            }}
        }}

        function fallbackCopy(text, onDone) {{
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.style.position = 'fixed';
            ta.style.opacity = '0';
            document.body.appendChild(ta);
            ta.focus();
            ta.select();
            try {{
                document.execCommand('copy');
                onDone();
            }} finally {{
                document.body.removeChild(ta);
            }}
        }}

        function copyStack(btn) {{
            copyText(document.getElementById('stack-code').innerText, btn);
        }}

        function copyDiscordSummary(btn) {{
            copyText(document.getElementById('discord-md').value, btn);
        }}

        document.addEventListener('keydown', e => {{
            if (e.target && (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA')) return;
            const tabMap = {{ '1': 0, '2': 1, '3': 2, '4': 3 }};
            if (e.key in tabMap) {{
                const btns = document.querySelectorAll('.tab-btn');
                btns[tabMap[e.key]]?.click();
            }}
        }});

        applyModFilters();
    </script>
</body>
</html>";
    }

    private static string BuildParsedStackHtml(string? stackTrace, string? culpritId, string? culpritName)
    {
        if (string.IsNullOrWhiteSpace(stackTrace))
        {
            return @"<div class=""empty-state""><p class=""empty-title"">Call stack unavailable</p><p class=""empty-desc"">No managed stack frames were captured for this crash.</p></div>";
        }

        var lines = stackTrace!
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        var sb = new StringBuilder();
        int frameNum = 0;

        foreach (var line in lines)
        {
            bool isAtFrame = TryStripStackFramePrefix(line, out string displayLine);

            bool isCulprit = !string.IsNullOrEmpty(culpritId) &&
                             displayLine.IndexOf(culpritId!, StringComparison.OrdinalIgnoreCase) >= 0;

            bool isSystem = displayLine.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                            displayLine.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
                            displayLine.StartsWith("TaleWorlds.", StringComparison.OrdinalIgnoreCase);

            string cls;
            string origin;
            if (!isAtFrame)
            {
                cls = "is-culprit";
                origin = "Exception";
            }
            else if (isCulprit)
            {
                cls = "is-culprit";
                origin = "Culprit";
            }
            else if (!isSystem)
            {
                cls = "is-mod";
                origin = "Mod";
            }
            else
            {
                cls = "is-system";
                origin = displayLine.StartsWith("TaleWorlds.", StringComparison.OrdinalIgnoreCase) ? "Engine" : "Runtime";
            }

            string idxStr = isAtFrame ? $"#{frameNum++}" : "—";

            sb.Append($@"<div class=""frame-row {cls}"">
                <span class=""frame-idx"">{idxStr}</span>
                <span class=""frame-origin"">{origin}</span>
                <span class=""frame-code"">{WebUtility.HtmlEncode(displayLine)}</span>
            </div>");
        }

        return sb.ToString();
    }

    private static readonly string[] LocalizedFramePrefixes =
    {
        "at ",
        "в ",
        "bei ",
        "à ",
        "en ",
        "in ",
        "em "
    };

    private static bool TryStripStackFramePrefix(string line, out string frameBody)
    {
        foreach (var prefix in LocalizedFramePrefixes)
        {
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && line.Length > prefix.Length)
            {
                frameBody = line.Substring(prefix.Length);
                return true;
            }
        }

        frameBody = line;
        return false;
    }

    private static bool IsRuntimeFallback(ModInfoDto m)
    {
        if (string.Equals(m.Name, "System", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Name, "Steamworks.NET", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Name, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Name, "GalaxyCSharp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Id, "BannerlordWatchdog", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Name, "Bannerlord.Watchdog.SubModule", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Name, "Bannerlord.Watchdog.Shared", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Name, "HarmonySharedState", StringComparison.OrdinalIgnoreCase) ||
            (m.Name != null && m.Name.StartsWith("MonoMod.", StringComparison.OrdinalIgnoreCase)) ||
            (m.Name != null && m.Name.IndexOf(".AutoGenerated.", StringComparison.OrdinalIgnoreCase) >= 0) ||
            (m.Id != null && m.Id.IndexOf(".AutoGenerated.", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(m.AssemblyPath))
        {
            var normalized = m.AssemblyPath!.Replace('/', '\\');
            if (normalized.IndexOf(@"\Windows\Microsoft.NET\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Microsoft.Net\assembly\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Mount & Blade II Bannerlord\bin\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Modules\Native\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Modules\SandBox\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Modules\SandBoxCore\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Modules\StoryMode\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Modules\CustomBattle\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Modules\BirthAndDeath\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\Modules\NavalDLC\", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static string ShortenPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "—";
        var p = path!.Replace('/', '\\');
        int idx = p.IndexOf(@"\Modules\", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) return path!.Substring(idx + 1);
        idx = p.IndexOf(@"\workshop\content\261550\", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) return "Workshop\\" + path!.Substring(idx + 25);
        idx = p.IndexOf(@"\bin\Win64_Shipping_Client\", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) return path!.Substring(idx + 1);
        idx = p.IndexOf(@"\Microsoft.NET\", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) return ".NET\\" + Path.GetFileName(path);
        idx = p.IndexOf(@"\Microsoft.Net\assembly\", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) return "GAC\\" + Path.GetFileName(path);
        return path!;
    }
}
