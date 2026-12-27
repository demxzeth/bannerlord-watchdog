using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.Cli.Ui;

public static class ConsoleRenderer
{
    private static readonly object ConsoleLock = new();
    private static bool _ansiEnabled;
    private static bool _ansiChecked;
    private static bool _spinnerActive;
    public static volatile bool SuppressLiveLogs;

    private const int STD_INPUT_HANDLE = -10;
    private const int STD_OUTPUT_HANDLE = -11;
    private const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004;
    private const uint ENABLE_QUICK_EDIT_MODE = 0x0040;
    private const uint ENABLE_EXTENDED_FLAGS = 0x0080;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    private const int CanvasWidth = 104;
    private const int CanvasHeight = 26;

    private static readonly char[] MatrixChars = "01░▒▓|/\\:;+=-*#<>[]".ToCharArray();
    private static readonly char[] GlitchChars = "█▓▒░#@$%&*+=-/\\01".ToCharArray();
    private static readonly string[] SpinnerFrames = { "|", "/", "-", "\\" };

    // Sharp elongated predatory wolf/hound — Frame A: Wide Open Jaws (26 lines)
    private static readonly string[] DogOpen =
    {
        "        ▄▀                                              ",
        "       ▄██▄      ▄▀                                     ",
        "      ▄█▓▒█▄    ▄██                                     ",
        "     ▄█▓░▒██▄  ▄█▓█▄                                    ",
        "     ██▓░░▒██▄▄█▓▒██▄                                   ",
        "    ▄██▓░░▒▓████▓▒▓██▄                                  ",
        "    ███▓░░▒▓▓██████████▄▄                               ",
        "   ▄███▓░▒▓▓██████████████▄▄                            ",
        "  ▄████▓▒▓▓██████████████████▄▄                         ",
        "  █████▓▓████████▀▄▄  ▀█████████▄▄▄▄▄▄▄                 ",
        " ▄███████████████▄  ▀▀▄▄██████████▓▓▒▒▒▒▓▓██████▄▄  ▄   ",
        " ██████████████████▄▄▄▄▄████████████▓▓▓▓███████████▀▀█  ",
        "▄██████████████████▓▓▓▓████████████████████████████▄▄▀  ",
        "████████████████▓▓▒▓▓█████████████████████████████▀▀    ",
        "███████████████▓▒▓▓███████████████▀▀▀▀▀▀▀▀█▀▀▀█▀▀       ",
        "██████████████▓▓█████████████▀▀▀  ▀█▀█▀█▀ █▀  ▀█        ",
        "█████████████▓████████████▀         ▀ ▀   ▀    ▀        ",
        "████████████▓▒██████████▀                               ",
        "███████████▓▒▓█████████▀                                ",
        "██████████▓▒▓██████████▄                                ",
        "█████████▓▒▓████████████▄                               ",
        "████████▓▒▓██████████████▄         ▄  ▄     ▄           ",
        "███████▓▒▓████████████████▄▄    ▄▄▄█▄▄█▄▄▄▄██▄          ",
        "██████▓▒▓███████████████████▄▄▄██████████████▀          ",
        "█████▓▒▓███████████████████████████████▀▀▀▀             ",
        "████▓▒▓██████████████████████▀▀▀▀▀▀                     "
    };

    // Sharp elongated predatory wolf/hound — Frame B: Half-Closed Jaws (26 lines)
    private static readonly string[] DogHalf =
    {
        "        ▄▀                                              ",
        "       ▄██▄      ▄▀                                     ",
        "      ▄█▓▒█▄    ▄██                                     ",
        "     ▄█▓░▒██▄  ▄█▓█▄                                    ",
        "     ██▓░░▒██▄▄█▓▒██▄                                   ",
        "    ▄██▓░░▒▓████▓▒▓██▄                                  ",
        "    ███▓░░▒▓▓██████████▄▄                               ",
        "   ▄███▓░▒▓▓██████████████▄▄                            ",
        "  ▄████▓▒▓▓██████████████████▄▄                         ",
        "  █████▓▓████████▀▄▄  ▀█████████▄▄▄▄▄▄▄                 ",
        " ▄███████████████▄  ▀▀▄▄██████████▓▓▒▒▒▒▓▓██████▄▄  ▄   ",
        " ██████████████████▄▄▄▄▄████████████▓▓▓▓███████████▀▀█  ",
        "▄██████████████████▓▓▓▓████████████████████████████▄▄▀  ",
        "████████████████▓▓▒▓▓█████████████████████████████▀▀    ",
        "███████████████▓▒▓▓███████████████▀▀▀▀▀▀▀▀█▀▀▀█▀▀       ",
        "██████████████▓▓█████████████▀▀▀  ▀█▀█▀█▀ █▀  ▀█        ",
        "█████████████▓████████████▀         ▀ ▀   ▀    ▀        ",
        "████████████▓▒███████████▄         ▄  ▄     ▄           ",
        "███████████▓▒▓█████████████▄▄   ▄▄▄█▄▄█▄▄▄▄██▄          ",
        "██████████▓▒▓█████████████████▄██████████████▀          ",
        "█████████▓▒▓███████████████████████████▀▀▀▀             ",
        "████████▓▒▓███████████████████▀▀▀▀▀▀                    ",
        "███████▓▒▓███████████████▀                              ",
        "██████▓▒▓█████████████▀                                 ",
        "█████▓▒▓███████████▀                                    ",
        "████▓▒▓█████████▀                                       "
    };

    // Sharp elongated predatory wolf/hound — Frame C: Jaws Snapped Shut (BITE!) (26 lines)
    private static readonly string[] DogClosed =
    {
        "        ▄▀                                              ",
        "       ▄██▄      ▄▀                                     ",
        "      ▄█▓▒█▄    ▄██                                     ",
        "     ▄█▓░▒██▄  ▄█▓█▄                                    ",
        "     ██▓░░▒██▄▄█▓▒██▄                                   ",
        "    ▄██▓░░▒▓████▓▒▓██▄                                  ",
        "    ███▓░░▒▓▓██████████▄▄                               ",
        "   ▄███▓░▒▓▓██████████████▄▄                            ",
        "  ▄████▓▒▓▓██████████████████▄▄                         ",
        "  █████▓▓████████▀▄▄  ▀█████████▄▄▄▄▄▄▄                 ",
        " ▄███████████████▄  ▀▀▄▄██████████▓▓▒▒▒▒▓▓██████▄▄  ▄   ",
        " ██████████████████▄▄▄▄▄████████████▓▓▓▓███████████▀▀█  ",
        "▄██████████████████▓▓▓▓████████████████████████████▄▄▀  ",
        "████████████████▓▓▒▓▓█████████████████████████████▀▀    ",
        "███████████████▓▒▓▓███████████████▀▀▀▀▀▀▀▀█▀▀▀█▀▀       ",
        "██████████████▓▓█████████████▀▀▀  ▀█▄█▀█▄█▀▄█▀██        ",
        "█████████████▓████████████████▄▄▄▄▄█▀█▄█▀█▄██▄██▄       ",
        "████████████▓▒█████████████████████████████████▀        ",
        "███████████▓▒▓███████████████████████████▀▀▀▀           ",
        "██████████▓▒▓█████████████████▀▀▀▀▀▀▀▀                  ",
        "█████████▓▒▓██████████████▀                             ",
        "████████▓▒▓████████████▀                                ",
        "███████▓▒▓███████████▀                                  ",
        "██████▓▒▓██████████▀                                    ",
        "█████▓▒▓█████████▀                                      ",
        "████▓▒▓████████▀                                        "
    };

    // Interface overlay revealed when the jaws snap open again (row -> (startCol, text))
    private static readonly (int Col, string Text)?[] UiOverlay =
    {
        (27, "B A N N E R L O R D   //   C R A S H   S E N T I N E L   v 2 . 0"),
        (26, "██╗    ██╗ █████╗ ████████╗ ██████╗██╗  ██╗██████╗  ██████╗  ██████╗"),
        (26, "██║    ██║██╔══██╗╚══██╔══╝██╔════╝██║  ██║██╔══██╗██╔═══██╗██╔════╝"),
        (26, "██║ █╗ ██║███████║   ██║   ██║     ███████║██║  ██║██║   ██║██║  ███╗"),
        (26, "██║███╗██║██╔══██║   ██║   ██║     ██╔══██║██║  ██║██║   ██║██║   ██║"),
        (26, "╚███╔███╔╝██║  ██║   ██║   ╚██████╗██║  ██║██████╔╝╚██████╔╝╚██████╔╝"),
        (27, "╚══╝╚══╝ ╚═╝  ╚═╝   ╚═╝    ╚═════╝╚═╝  ╚═╝╚═════╝  ╚═════╝  ╚═════╝"),
        null,
        null,
        (56, "──────────────────────────────────────────────"),
        (56, "[SYS] IPC PIPE : BannerlordWatchdogPipe_v1"),
        (56, "[SYS] ENGINE   : Mount & Blade II Bannerlord"),
        (56, "[SYS] DETECTOR : Harmony v2 IL + XML Tracer"),
        (56, "[SYS] FAILSAFE : Auto MiniDump on 20s Freeze"),
        (56, "──────────────────────────────────────────────"),
        null,
        null,
        (33, "┌──────────────────────────────────────────────────────────────────┐"),
        (33, "│  [●] WATCHER ONLINE  //  MONITORING PROCESSES & CRASH STREAMS    │"),
        (33, "│  >> [CTRL+C] Detach   |   Reports: HTML + JSON   |   Mode: AUTO  │"),
        (33, "└──────────────────────────────────────────────────────────────────┘"),
        null,
        null,
        null,
        null,
        null
    };

    private static void EnsureConsoleConfigured()
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }

        if (!_ansiChecked)
        {
            _ansiChecked = true;
            if (!Console.IsOutputRedirected)
            {
                if (OperatingSystem.IsWindows())
                {
                    try
                    {
                        // Disable QuickEdit Mode so clicking inside the console NEVER freezes stdout / IPC
                        var inHandle = GetStdHandle(STD_INPUT_HANDLE);
                        if (inHandle != IntPtr.Zero && GetConsoleMode(inHandle, out uint inMode))
                        {
                            inMode &= ~ENABLE_QUICK_EDIT_MODE;
                            inMode |= ENABLE_EXTENDED_FLAGS;
                            SetConsoleMode(inHandle, inMode);
                        }

                        var handle = GetStdHandle(STD_OUTPUT_HANDLE);
                        if (handle != IntPtr.Zero && GetConsoleMode(handle, out uint mode))
                        {
                            if ((mode & ENABLE_VIRTUAL_TERMINAL_PROCESSING) == 0)
                            {
                                SetConsoleMode(handle, mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);
                            }
                            if (GetConsoleMode(handle, out uint updated))
                            {
                                _ansiEnabled = (updated & ENABLE_VIRTUAL_TERMINAL_PROCESSING) != 0;
                            }
                        }
                    }
                    catch
                    {
                        _ansiEnabled = false;
                    }

                    try
                    {
                        int targetWidth = Math.Min(110, Console.LargestWindowWidth);
                        int targetHeight = Math.Min(40, Console.LargestWindowHeight);
                        if (targetWidth >= CanvasWidth)
                        {
                            if (Console.BufferWidth < targetWidth) Console.BufferWidth = targetWidth;
                            if (Console.WindowWidth < targetWidth) Console.WindowWidth = targetWidth;
                        }
                        if (targetHeight >= 32 && Console.WindowHeight < targetHeight)
                        {
                            Console.WindowHeight = targetHeight;
                        }
                        Console.Title = "BANNERLORD WATCHDOG // SENTINEL";
                    }
                    catch { }
                }
                else
                {
                    // Linux / SteamOS (Konsole, xterm, Kitty, etc.) supports ANSI TrueColor natively
                    var noColor = Environment.GetEnvironmentVariable("NO_COLOR");
                    var term = Environment.GetEnvironmentVariable("TERM");
                    _ansiEnabled = string.IsNullOrEmpty(noColor) && !string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);
                    try { Console.Title = "BANNERLORD WATCHDOG // SENTINEL"; } catch { }
                }
            }
        }
    }

    // Strict Noir Monochrome Palette: pure Black, White & Shades of Gray
    private static string Gray(int v) => _ansiEnabled ? $"\x1b[38;2;{v};{v};{v}m" : string.Empty;
    private static string BoldWhite() => _ansiEnabled ? "\x1b[1;38;2;255;255;255m" : string.Empty;
    private static string Inverted() => _ansiEnabled ? "\x1b[1;30;107m" : string.Empty;
    private static string Reset() => _ansiEnabled ? "\x1b[0m" : string.Empty;

    public static void PrintBanner(bool animate = true)
    {
        lock (ConsoleLock)
        {
            EnsureConsoleConfigured();
            bool canAnimate = animate && !Console.IsOutputRedirected && _ansiEnabled;

            try
            {
                if (!Console.IsOutputRedirected) Console.Clear();
            }
            catch { }

            if (!canAnimate)
            {
                RenderStaticFinal();
                return;
            }

            try
            {
                Console.CursorVisible = false;
                RunNoirMatrixJawAnimation();
            }
            catch
            {
                try { Console.Clear(); } catch { }
                RenderStaticFinal();
            }
            finally
            {
                try { Console.CursorVisible = true; } catch { }
            }
        }
    }

    private static bool SkipRequested()
    {
        try
        {
            if (Console.KeyAvailable)
            {
                while (Console.KeyAvailable) Console.ReadKey(true);
                return true;
            }
        }
        catch { }
        return false;
    }

    private static bool WaitOrSkip(int ms)
    {
        const int step = 16;
        for (int elapsed = 0; elapsed < ms; elapsed += step)
        {
            if (SkipRequested()) return true;
            Thread.Sleep(Math.Min(step, ms - elapsed));
        }
        return SkipRequested();
    }

    private static void RunNoirMatrixJawAnimation()
    {
        var rng = new Random();

        // Initialize monochrome Matrix Rain column drops across CanvasWidth
        var drops = new int[CanvasWidth];
        var speeds = new int[CanvasWidth];
        for (int x = 0; x < CanvasWidth; x++)
        {
            drops[x] = rng.Next(-CanvasHeight, CanvasHeight);
            speeds[x] = rng.Next(1, 3);
        }

        // =========================================================================
        // PHASE 1: Monochrome Matrix Rain -> Dog Materializes with Glitch (~750ms)
        // =========================================================================
        const int phase1Frames = 18;
        for (int f = 0; f < phase1Frames; f++)
        {
            if (SkipRequested()) { RenderFinalFrame(1.0, rng, eyeFlash: false); return; }

            double reveal = Math.Max(0.0, (f - 4) / (double)(phase1Frames - 5)); // starts revealing at frame 4
            bool glitchTick = f == 8 || f == 13 || f == 16;

            var sb = new StringBuilder(CanvasHeight * 240);
            sb.Append("\x1b[H");

            for (int y = 0; y < CanvasHeight; y++)
            {
                int rowShift = (glitchTick && (y == 9 || y == 15 || y == 22)) ? rng.Next(-3, 4) : 0;
                string dogRow = DogOpen[y];

                for (int x = 0; x < CanvasWidth; x++)
                {
                    int sx = x - rowShift;
                    char dogChar = (sx >= 0 && sx < dogRow.Length) ? dogRow[sx] : ' ';

                    // Matrix rain trail intensity at (x, y)
                    int dist = drops[x] - y;
                    bool inRain = dist >= 0 && dist < 8 && (x % 2 == 0 || f < 10);

                    if (dogChar != ' ' && reveal > 0 && ((y / (double)CanvasHeight) <= reveal * 1.15))
                    {
                        // Decrypting dog pixels out of matrix noise
                        if (reveal < 0.85 && rng.NextDouble() > reveal + 0.15)
                        {
                            sb.Append(Gray(175)).Append(MatrixChars[rng.Next(MatrixChars.Length)]);
                        }
                        else if (glitchTick && rowShift != 0 && rng.NextDouble() < 0.35)
                        {
                            sb.Append(BoldWhite()).Append(GlitchChars[rng.Next(GlitchChars.Length)]);
                        }
                        else
                        {
                            sb.Append(StyleDogChar(dogChar, y, sx, eyeFlash: f == 16, boost: 0));
                        }
                    }
                    else if (inRain && reveal < 0.92)
                    {
                        double fade = 1.0 - reveal * 0.85;
                        int rainShade = dist == 0 ? (int)(225 * fade) : (int)((145 - dist * 16) * fade);
                        rainShade = Math.Max(30, rainShade);
                        sb.Append(Gray(rainShade)).Append(MatrixChars[(x * 7 + y * 3 + f) % MatrixChars.Length]);
                    }
                    else
                    {
                        sb.Append(' ');
                    }
                }
                sb.Append(Reset()).Append("\x1b[K\n");
            }

            // Advance rain drops
            for (int x = 0; x < CanvasWidth; x++)
            {
                drops[x] += speeds[x];
                if (drops[x] - 8 > CanvasHeight) drops[x] = rng.Next(-6, 0);
            }

            Console.Write(sb.ToString());
            Thread.Sleep(40);
        }

        // Brief predatory hold with open empty mouth + subtle eye glint
        RenderDogOnlyFrame(DogOpen, rng, glitchMode: 0, eyeFlash: false, boost: 0);
        if (WaitOrSkip(220)) { RenderFinalFrame(1.0, rng, eyeFlash: false); return; }

        // =========================================================================
        // PHASE 2: JAW SNAP SHUT (BITE!) + HEAVY MONOCHROME GLITCH IMPACT (~550ms)
        // =========================================================================
        // Half-closed (fast snap)
        RenderDogOnlyFrame(DogHalf, rng, glitchMode: 0, eyeFlash: true, boost: 15);
        if (WaitOrSkip(65)) { RenderFinalFrame(1.0, rng, eyeFlash: false); return; }

        // IMPACT FRAME 1: Jaws locked + white flash + horizontal glitch tear!
        RenderDogOnlyFrame(DogClosed, rng, glitchMode: 1, eyeFlash: true, boost: 55);
        if (WaitOrSkip(60)) { RenderFinalFrame(1.0, rng, eyeFlash: false); return; }

        // IMPACT FRAME 2: Recoil slice + inverted teeth flash!
        RenderDogOnlyFrame(DogClosed, rng, glitchMode: 2, eyeFlash: true, boost: 25);
        if (WaitOrSkip(65)) { RenderFinalFrame(1.0, rng, eyeFlash: false); return; }

        // Locked silence
        RenderDogOnlyFrame(DogClosed, rng, glitchMode: 0, eyeFlash: false, boost: 0);
        if (WaitOrSkip(240)) { RenderFinalFrame(1.0, rng, eyeFlash: false); return; }

        // =========================================================================
        // PHASE 3: JAWS RIP OPEN + GLITCH MATRIX DECRYPTION OF FULL UI (~720ms)
        // =========================================================================
        // Half open with pre-burst glitch
        RenderDogOnlyFrame(DogHalf, rng, glitchMode: 2, eyeFlash: true, boost: 15);
        if (WaitOrSkip(65)) { RenderFinalFrame(1.0, rng, eyeFlash: false); return; }

        // Wide open + UI erupts from inside the jaws and decrypts from Matrix glyphs!
        const int decryptSteps = 14;
        for (int step = 1; step <= decryptSteps; step++)
        {
            if (SkipRequested()) { RenderFinalFrame(1.0, rng, eyeFlash: false); return; }
            double progress = step / (double)decryptSteps;
            bool eyeGlint = step == 3 || step == decryptSteps - 1;
            RenderFinalFrame(progress, rng, eyeFlash: eyeGlint);
            Thread.Sleep(42);
        }

        // Final crisp static frame
        RenderFinalFrame(1.0, rng, eyeFlash: false);
    }

    private static void RenderDogOnlyFrame(string[] dogFrame, Random rng, int glitchMode, bool eyeFlash, int boost)
    {
        var sb = new StringBuilder(CanvasHeight * 220);
        sb.Append("\x1b[H");

        for (int y = 0; y < CanvasHeight; y++)
        {
            string row = dogFrame[y];
            int shift = 0;
            bool invertSlice = false;

            if (glitchMode == 1 && (y == 9 || y == 15 || y == 16 || y == 17 || y == 21))
            {
                shift = rng.Next(-4, 5);
            }
            else if (glitchMode == 2 && (y == 15 || y == 16))
            {
                shift = y == 15 ? 3 : -2;
                invertSlice = true;
            }

            if (shift > 0) sb.Append(new string(' ', shift));

            for (int x = 0; x < row.Length; x++)
            {
                int sx = shift < 0 ? x - shift : x;
                if (sx >= row.Length) break;
                char c = row[sx];

                if (c == ' ')
                {
                    if (glitchMode == 1 && y >= 14 && y <= 18 && x >= 30 && x < 54 && rng.NextDouble() < 0.12)
                    {
                        sb.Append(Gray(180)).Append(GlitchChars[rng.Next(GlitchChars.Length)]);
                    }
                    else
                    {
                        sb.Append(' ');
                    }
                }
                else if (invertSlice && sx >= 30)
                {
                    sb.Append(Inverted()).Append(c).Append(Reset());
                }
                else if (glitchMode == 1 && shift != 0 && rng.NextDouble() < 0.20)
                {
                    sb.Append(BoldWhite()).Append(GlitchChars[rng.Next(GlitchChars.Length)]);
                }
                else
                {
                    sb.Append(StyleDogChar(c, y, sx, eyeFlash, boost));
                }
            }

            sb.Append(Reset()).Append("\x1b[K\n");
        }

        sb.Append("\x1b[K\n");
        Console.Write(sb.ToString());
    }

    private static void RenderFinalFrame(double uiProgress, Random rng, bool eyeFlash)
    {
        var sb = new StringBuilder(CanvasHeight * 260);
        sb.Append("\x1b[H");

        bool doGlitch = uiProgress < 0.85 && rng.NextDouble() < 0.35;
        int glitchRow = doGlitch ? rng.Next(1, 21) : -1;

        for (int y = 0; y < CanvasHeight; y++)
        {
            string dogRow = DogOpen[y];
            var overlay = UiOverlay[y];

            int maxCol = dogRow.Length;
            if (overlay.HasValue)
            {
                maxCol = Math.Max(maxCol, overlay.Value.Col + overlay.Value.Text.Length);
            }

            for (int x = 0; x < maxCol; x++)
            {
                bool inOverlay = overlay.HasValue && x >= overlay.Value.Col && x < overlay.Value.Col + overlay.Value.Text.Length;
                if (inOverlay)
                {
                    var ov = overlay!.Value;
                    int localIdx = x - ov.Col;
                    int totalLen = ov.Text.Length;
                    char target = ov.Text[localIdx];

                    // Wave sweeps left-to-right outward from the dog's mouth
                    double charThreshold = (localIdx / (double)Math.Max(1, totalLen)) * 0.72;

                    if (uiProgress < charThreshold)
                    {
                        // Leading edge of matrix decrypt wave
                        if (charThreshold - uiProgress < 0.14 && target != ' ')
                        {
                            sb.Append(Gray(135)).Append(MatrixChars[rng.Next(MatrixChars.Length)]);
                        }
                        else
                        {
                            sb.Append(' ');
                        }
                    }
                    else if (uiProgress < charThreshold + 0.18 && target != ' ' && uiProgress < 1.0)
                    {
                        // Actively scrambling glyph -> bright white flash
                        sb.Append(BoldWhite()).Append(GlitchChars[rng.Next(GlitchChars.Length)]);
                    }
                    else if (y == glitchRow && target != ' ' && rng.NextDouble() < 0.18)
                    {
                        sb.Append(Gray(220)).Append(GlitchChars[rng.Next(GlitchChars.Length)]);
                    }
                    else
                    {
                        sb.Append(StyleUiChar(target, y, localIdx, totalLen));
                    }
                }
                else if (x < dogRow.Length && dogRow[x] != ' ')
                {
                    sb.Append(StyleDogChar(dogRow[x], y, x, eyeFlash, boost: 0));
                }
                else
                {
                    sb.Append(' ');
                }
            }

            sb.Append(Reset()).Append("\x1b[K\n");
        }

        // Bottom crisp monochrome divider once UI is revealed
        if (uiProgress >= 0.95)
        {
            sb.Append(Gray(75)).Append(new string('─', 100)).Append(Reset()).Append("\x1b[K\n");
        }
        else
        {
            int barLen = (int)(100 * uiProgress);
            sb.Append(Gray(110)).Append(new string('─', barLen)).Append(Reset()).Append("\x1b[K\n");
        }

        Console.Write(sb.ToString());
    }

    private static string StyleDogChar(char c, int y, int x, bool eyeFlash, int boost)
    {
        // Glowing slanted predator eye region (rows 9..10, cols 17..23)
        if ((y == 9 || y == 10) && x >= 17 && x <= 23 && (c == '▄' || c == '█' || c == '▀'))
        {
            return eyeFlash ? $"{Inverted()}{c}{Reset()}" : $"{BoldWhite()}{c}{Reset()}";
        }

        // Sharp dark nose tip (rows 10..12, cols >= 50)
        if (y >= 10 && y <= 12 && x >= 50)
        {
            return $"{Gray(Math.Clamp(95 + boost, 60, 255))}{c}";
        }

        // Razor-sharp teeth (upper rows 15..16, lower rows 21..22, cols >= 32) -> bright pure white
        bool isTeeth = ((y == 15 || y == 16 || y == 21 || y == 22) && x >= 32);
        if (isTeeth)
        {
            return $"{BoldWhite()}{c}{Reset()}";
        }

        // Volume shading across fur & snout using pure grayscale
        int shade = c switch
        {
            '█' => 205,
            '▀' or '▄' => 220,
            '▓' => 150,
            '▒' => 110,
            '░' => 75,
            _ => 180
        };

        // Slight snout highlight
        if (x >= 38 && x < 50 && y >= 10 && y <= 14) shade += 20;
        shade = Math.Clamp(shade + boost, 40, 255);

        return $"{Gray(shade)}{c}";
    }

    private static string StyleUiChar(char c, int y, int localIdx, int totalLen)
    {
        if (c == ' ') return " ";

        // Subtitle above WATCHDOG
        if (y == 0)
        {
            return $"{Gray(155)}{c}";
        }

        // Massive WATCHDOG block logo — sleek horizontal monochrome metallic gradient (white -> silver)
        if (y >= 1 && y <= 6)
        {
            double ratio = localIdx / (double)Math.Max(1, totalLen);
            int v = (int)(255 - ratio * 85);
            return c == '█' ? $"{BoldWhite()}{Gray(v)}{c}" : $"{Gray(Math.Max(95, v - 80))}{c}";
        }

        // [SYS] telemetry lines
        if (y == 9 || y == 14)
        {
            return $"{Gray(80)}{c}";
        }
        if (y >= 10 && y <= 13)
        {
            if (localIdx < 5) return $"{BoldWhite()}{c}{Reset()}";       // [SYS]
            if (localIdx < 16) return $"{Gray(155)}{c}";                  // label
            return $"{Gray(225)}{c}";                                     // value
        }

        // Mouth status box (lines 17..20)
        if (y == 17 || y == 20)
        {
            return $"{Gray(115)}{c}";
        }
        if (y == 18)
        {
            if (c == '│') return $"{Gray(115)}{c}";
            if (localIdx >= 3 && localIdx <= 21) return $"{BoldWhite()}{c}{Reset()}"; // [●] WATCHER ONLINE
            return $"{Gray(195)}{c}";
        }
        if (y == 19)
        {
            if (c == '│') return $"{Gray(115)}{c}";
            return $"{Gray(155)}{c}";
        }

        return $"{Gray(200)}{c}";
    }

    private static void RenderStaticFinal()
    {
        for (int y = 0; y < CanvasHeight; y++)
        {
            string dogRow = DogOpen[y];
            var overlay = UiOverlay[y];
            int maxCol = dogRow.Length;
            if (overlay.HasValue) maxCol = Math.Max(maxCol, overlay.Value.Col + overlay.Value.Text.Length);

            var line = new char[maxCol];
            for (int x = 0; x < maxCol; x++)
            {
                if (overlay.HasValue && x >= overlay.Value.Col && x < overlay.Value.Col + overlay.Value.Text.Length)
                    line[x] = overlay.Value.Text[x - overlay.Value.Col];
                else if (x < dogRow.Length)
                    line[x] = dogRow[x];
                else
                    line[x] = ' ';
            }

            Console.ForegroundColor = y <= 6 ? ConsoleColor.White : ConsoleColor.Gray;
            Console.WriteLine(new string(line));
        }

        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine(new string('─', 100));
        Console.ResetColor();
    }

    public static void RenderWaitingSpinner(string message, int tick)
    {
        if (Console.IsOutputRedirected) return;

        lock (ConsoleLock)
        {
            _spinnerActive = true;
            var spin = SpinnerFrames[tick % SpinnerFrames.Length];

            const int barLen = 10;
            int cycle = (barLen - 1) * 2;
            int pos = tick % cycle;
            if (pos >= barLen) pos = cycle - pos;

            var bar = new StringBuilder(barLen);
            for (int i = 0; i < barLen; i++)
            {
                int dist = Math.Abs(i - pos);
                bar.Append(dist == 0 ? '█' : (dist == 1 ? '▓' : (dist == 2 ? '▒' : '░')));
            }

            if (_ansiEnabled)
            {
                Console.Write(
                    $"\r{BoldWhite()}[{spin}]{Reset()} " +
                    $"{Gray(185)}[{bar}]{Reset()} " +
                    $"{Gray(165)}{message}{Reset()}   \x1b[K");
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.Gray;
                Console.Write($"\r[{spin}] [{bar}] {message}   ");
                Console.ResetColor();
            }
        }
    }

    public static void ClearSpinnerLine()
    {
        if (Console.IsOutputRedirected) return;

        lock (ConsoleLock)
        {
            if (!_spinnerActive) return;
            _spinnerActive = false;

            if (_ansiEnabled)
            {
                Console.Write("\r\x1b[2K");
            }
            else
            {
                try
                {
                    int w = Math.Max(80, Console.WindowWidth - 1);
                    Console.Write("\r" + new string(' ', w) + "\r");
                }
                catch
                {
                    Console.Write("\r" + new string(' ', 80) + "\r");
                }
            }
        }
    }

    public static void PrintStatus(string status, ConsoleColor color = ConsoleColor.White)
    {
        lock (ConsoleLock)
        {
            if (_ansiEnabled)
            {
                bool isAlert = color == ConsoleColor.Red || color == ConsoleColor.Magenta;
                bool isHighlight = color == ConsoleColor.Green || color == ConsoleColor.Yellow;

                if (isAlert)
                {
                    Console.WriteLine($"{Inverted()} ALERT {Reset()} {BoldWhite()}{status}{Reset()}");
                }
                else
                {
                    int textShade = isHighlight ? 245 : 190;
                    Console.WriteLine($"{Gray(115)}[STATUS]{Reset()} {Gray(textShade)}{status}{Reset()}");
                }
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write("[STATUS] ");
                Console.ForegroundColor = (color == ConsoleColor.Red || color == ConsoleColor.Green)
                    ? ConsoleColor.White
                    : ConsoleColor.Gray;
                Console.WriteLine(status);
                Console.ResetColor();
            }
        }
    }

    public static void RenderLog(LogMessageDto log)
    {
        lock (ConsoleLock)
        {
            var timeStr = $"[{log.Timestamp:HH:mm:ss.fff}]";
            var srcStr = $"[{log.Source,-11}]";

            if (_ansiEnabled)
            {
                string line = log.Level switch
                {
                    LogLevel.Trace or LogLevel.Debug =>
                        $"{Gray(95)}{timeStr} [DEBUG] {srcStr} {Gray(125)}{log.Message}{Reset()}",
                    LogLevel.Info =>
                        $"{Gray(100)}{timeStr} {Gray(165)}[INFO]  {Gray(135)}{srcStr} {Gray(215)}{log.Message}{Reset()}",
                    LogLevel.Warning =>
                        $"{Gray(100)}{timeStr} {BoldWhite()}[WARN]  {Gray(160)}{srcStr} {Gray(235)}{log.Message}{Reset()}",
                    LogLevel.Error =>
                        $"{Gray(100)}{timeStr} {Inverted()} ERROR {Reset()} {Gray(185)}{srcStr} {BoldWhite()}{log.Message}{Reset()}",
                    LogLevel.Crash =>
                        $"{Gray(100)}{timeStr} {Inverted()} CRASH {Reset()} {BoldWhite()}{srcStr} {log.Message}{Reset()}",
                    _ =>
                        $"{Gray(100)}{timeStr} {Gray(165)}[INFO]  {Gray(135)}{srcStr} {Gray(215)}{log.Message}{Reset()}"
                };

                Console.WriteLine(line);

                if (!string.IsNullOrEmpty(log.StackTrace) && log.Level >= LogLevel.Error)
                {
                    Console.WriteLine($"{Gray(145)}{log.StackTrace}{Reset()}");
                }
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write($"{timeStr} ");

                Console.ForegroundColor = log.Level >= LogLevel.Warning ? ConsoleColor.White : ConsoleColor.Gray;
                string tag = log.Level switch
                {
                    LogLevel.Trace or LogLevel.Debug => "[DEBUG] ",
                    LogLevel.Info => "[INFO]  ",
                    LogLevel.Warning => "[WARN]  ",
                    LogLevel.Error => "[ERROR] ",
                    LogLevel.Crash => "[CRASH] ",
                    _ => "[INFO]  "
                };
                Console.Write(tag);

                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write($"{srcStr} ");

                Console.ForegroundColor = log.Level >= LogLevel.Error ? ConsoleColor.White : ConsoleColor.Gray;
                Console.WriteLine(log.Message);

                if (!string.IsNullOrEmpty(log.StackTrace) && log.Level >= LogLevel.Error)
                {
                    Console.ForegroundColor = ConsoleColor.DarkGray;
                    Console.WriteLine(log.StackTrace);
                }

                Console.ResetColor();
            }
        }
    }

    public static void RenderHeartbeat(HeartbeatDto hb)
    {
        lock (ConsoleLock)
        {
            var memMb = hb.WorkingSetBytes / 1024 / 1024;
            try
            {
                if (!Console.IsOutputRedirected)
                {
                    Console.Title = $"Bannerlord Watchdog | Phase: {hb.Phase} | RAM: {memMb} MB | Thread: #{hb.ManagedThreadId}";
                }
            }
            catch { }
        }
    }
}
