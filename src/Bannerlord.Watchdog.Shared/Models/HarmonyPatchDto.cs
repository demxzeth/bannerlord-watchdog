namespace Bannerlord.Watchdog.Shared.Models;

public enum PatchKind
{
    Prefix,
    Postfix,
    Transpiler,
    Finalizer,
    Unknown
}

public class HarmonyPatchDto
{
    public PatchKind Kind { get; set; } = PatchKind.Unknown;
    public string OwnerMod { get; set; } = string.Empty;
    public string MethodName { get; set; } = string.Empty;
    public string DeclaringType { get; set; } = string.Empty;
    public int Priority { get; set; }
    public int Index { get; set; }
}
