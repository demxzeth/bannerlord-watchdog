using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Xml.Linq;

namespace Bannerlord.Watchdog.Cli;

public class ModManager
{
    private readonly GameInstallationInfo _gameInfo;

    public ModManager(GameInstallationInfo gameInfo)
    {
        _gameInfo = gameInfo;
    }

    /// <summary>
    /// Disables the specified mod in LauncherData.xml atomically with a one-time backup.
    /// Supports both real Bannerlord element-based XML (&lt;UserModData&gt;&lt;Id&gt;...&lt;/Id&gt;&lt;IsSelected&gt;false&lt;/IsSelected&gt;&lt;/UserModData&gt;)
    /// and legacy attribute-based format as fallback.
    /// </summary>
    public bool DisableModInLauncherData(string modId)
    {
        if (string.IsNullOrEmpty(_gameInfo.LauncherDataPath) || !File.Exists(_gameInfo.LauncherDataPath))
        {
            return false;
        }

        var canonicalId = ResolveSubModuleId(modId) ?? modId;

        try
        {
            var targetPath = _gameInfo.LauncherDataPath;
            var doc = XDocument.Load(targetPath);
            bool modified = false;

            foreach (var elem in doc.Descendants("UserModData"))
            {
                var idElem = elem.Element("Id");
                if (idElem != null &&
                    (string.Equals(idElem.Value.Trim(), canonicalId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(idElem.Value.Trim(), modId, StringComparison.OrdinalIgnoreCase)))
                {
                    var selectedElem = elem.Element("IsSelected");
                    if (selectedElem != null)
                    {
                        selectedElem.Value = "false";
                    }
                    else
                    {
                        elem.Add(new XElement("IsSelected", "false"));
                    }
                    modified = true;
                    continue;
                }

                var idAttr = elem.Attribute("Id");
                if (idAttr != null &&
                    (string.Equals(idAttr.Value.Trim(), canonicalId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(idAttr.Value.Trim(), modId, StringComparison.OrdinalIgnoreCase)))
                {
                    elem.SetAttributeValue("IsSelected", "false");
                    modified = true;
                }
            }

            if (modified)
            {
                var backupPath = targetPath + ".watchdog.bak";
                if (!File.Exists(backupPath))
                {
                    try { File.Copy(targetPath, backupPath, overwrite: false); } catch { }
                }

                var tmpPath = targetPath + ".tmp";
                doc.Save(tmpPath);
                File.Move(tmpPath, targetPath, overwrite: true);
                return true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ModManager] Error updating LauncherData.xml: {ex.Message}");
        }

        return false;
    }

    public string? ResolveSubModuleId(string modIdOrDll)
    {
        var dir = GetModDirectory(modIdOrDll);
        if (dir == null) return null;

        try
        {
            var subXml = Path.Combine(dir, "SubModule.xml");
            if (File.Exists(subXml))
            {
                var doc = XDocument.Load(subXml);
                var idVal = doc.Root?.Element("Id")?.Attribute("value")?.Value;
                if (!string.IsNullOrWhiteSpace(idVal)) return idVal.Trim();
            }
        }
        catch { }

        return null;
    }

    public string? GetModDirectory(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return null;

        // Guard against path traversal or rooted paths arriving over IPC
        bool safeFolderName = !Path.IsPathRooted(modId) &&
                              modId.IndexOf("..", StringComparison.Ordinal) < 0 &&
                              modId.IndexOfAny(new[] { '/', '\\', ':' }) < 0;

        foreach (var rootDir in GetSearchRoots())
        {
            if (!Directory.Exists(rootDir)) continue;

            // 1. Direct folder match (only for validated single-segment folder names inside rootDir)
            if (safeFolderName)
            {
                try
                {
                    var fullRoot = Path.GetFullPath(rootDir);
                    if (!fullRoot.EndsWith(Path.DirectorySeparatorChar.ToString()))
                        fullRoot += Path.DirectorySeparatorChar;

                    var directPath = Path.GetFullPath(Path.Combine(rootDir, modId));
                    var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (directPath.StartsWith(fullRoot, comparison) &&
                        Directory.Exists(directPath) &&
                        File.Exists(Path.Combine(directPath, "SubModule.xml")))
                    {
                        return directPath;
                    }
                }
                catch { }
            }

            // 2. Scan SubModule.xml inside each subfolder (covers Steam Workshop numeric folders too)
            try
            {
                foreach (var dir in Directory.GetDirectories(rootDir))
                {
                    var subXml = Path.Combine(dir, "SubModule.xml");
                    if (!File.Exists(subXml)) continue;

                    try
                    {
                        var doc = XDocument.Load(subXml);
                        var idVal = doc.Root?.Element("Id")?.Attribute("value")?.Value;
                        var nameVal = doc.Root?.Element("Name")?.Attribute("value")?.Value;

                        if (string.Equals(idVal, modId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(nameVal, modId, StringComparison.OrdinalIgnoreCase))
                        {
                            return dir;
                        }

                        foreach (var dllElem in doc.Descendants("DLLName"))
                        {
                            var dllVal = dllElem.Attribute("value")?.Value;
                            if (!string.IsNullOrEmpty(dllVal))
                            {
                                var dllNoExt = Path.GetFileNameWithoutExtension(dllVal);
                                if (string.Equals(dllNoExt, modId, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(dllVal, modId, StringComparison.OrdinalIgnoreCase))
                                {
                                    return dir;
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        return null;
    }

    private IEnumerable<string> GetSearchRoots()
    {
        if (!string.IsNullOrEmpty(_gameInfo.ModulesDir))
        {
            yield return _gameInfo.ModulesDir;
        }

        if (!string.IsNullOrEmpty(_gameInfo.RootDir))
        {
            string? workshopDir = null;
            try
            {
                workshopDir = Path.GetFullPath(Path.Combine(_gameInfo.RootDir, "..", "..", "workshop", "content", "261550"));
            }
            catch { }

            if (!string.IsNullOrEmpty(workshopDir) && Directory.Exists(workshopDir))
            {
                yield return workshopDir;
            }
        }
    }

    public bool OpenModFolderInExplorer(string modId)
    {
        var dir = GetModDirectory(modId);
        if (dir != null && Directory.Exists(dir))
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{dir}\"",
                        UseShellExecute = true
                    });
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "xdg-open",
                        ArgumentList = { dir },
                        UseShellExecute = false
                    });
                }
                return true;
            }
            catch { }
        }

        return false;
    }
}
