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
    /// Disables the specified mod in LauncherData.xml.
    /// Supports both real Bannerlord element-based XML (&lt;UserModData&gt;&lt;Id&gt;...&lt;/Id&gt;&lt;IsSelected&gt;false&lt;/IsSelected&gt;&lt;/UserModData&gt;)
    /// and legacy attribute-based format as fallback.
    /// </summary>
    public bool DisableModInLauncherData(string modId)
    {
        if (string.IsNullOrEmpty(_gameInfo.LauncherDataPath) || !File.Exists(_gameInfo.LauncherDataPath))
        {
            return false;
        }

        // Resolve canonical SubModule Id if a DLL name was supplied
        var canonicalId = ResolveSubModuleId(modId) ?? modId;

        try
        {
            var doc = XDocument.Load(_gameInfo.LauncherDataPath);
            bool modified = false;

            foreach (var elem in doc.Descendants("UserModData"))
            {
                // 1. Standard Bannerlord format: child elements <Id> and <IsSelected>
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

                // 2. Fallback: attribute-based format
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
                doc.Save(_gameInfo.LauncherDataPath);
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
        foreach (var rootDir in GetSearchRoots())
        {
            if (!Directory.Exists(rootDir)) continue;

            // 1. Direct folder match
            var directPath = Path.Combine(rootDir, modId);
            if (Directory.Exists(directPath) && File.Exists(Path.Combine(directPath, "SubModule.xml")))
            {
                return directPath;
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

                        // Match DLLName in SubModules (without .dll extension)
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

        // Also check Steam Workshop folder for Bannerlord (AppId 261550)
        // Typically: <SteamLibrary>\steamapps\common\Mount & Blade II Bannerlord -> ..\..\workshop\content\261550
        if (!string.IsNullOrEmpty(_gameInfo.RootDir))
        {
            string? workshopDir = null;
            try
            {
                workshopDir = Path.GetFullPath(Path.Combine(_gameInfo.RootDir, @"..\..\workshop\content\261550"));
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
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{dir}\"",
                    UseShellExecute = true
                });
                return true;
            }
            catch { }
        }

        return false;
    }
}
