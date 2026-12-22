namespace Bannerlord.Watchdog.Shared.Models;

public class ModInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public bool IsOfficial { get; set; }
    public string? AssemblyPath { get; set; }
    public string? DirectoryPath { get; set; }
    public bool IsSelected { get; set; } = true;
}
