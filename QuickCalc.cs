// QuickCalc: puts calculator answers back into Windows search.
//
// It runs in the background and watches the normal Windows search box. When what
// you type there is a calculation, the panel's right-hand pane shows the answer
// (AnswerPane.cs). Select the answer with the mouse and press Ctrl+C, right-click it,
// or click the Copy row. There is no window, tray icon or settings: to stop it, end QuickCalc.exe in Task
// Manager; to remove it, run uninstall-inside.ps1.
//
// Build with the C# compiler that ships with Windows (see build.ps1).
// Keep this file plain ASCII and C# 5: that compiler supports nothing newer.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

namespace QuickCalc
{
    // ------------------------------------------------------------------
    // Math engine
    // ------------------------------------------------------------------

    public sealed class CalcException : Exception
    {
        public CalcException(string message) : base(message) { }
    }

    public sealed class Evaluator
    {
        readonly string s;
        readonly double ans;
        int pos;
        bool lastPercent;     // the factor just parsed ended in a percent sign
        bool termIsPercent;   // the term just parsed was only "N%"

        Evaluator(string text, double ans)
        {
            s = text;
            this.ans = ans;
        }

        // True when the text is a calculation worth answering. A bare number or a
        // word is not, so normal searches (and Enter on them) are left alone.
        public static bool TryAnswer(string input, double ans, out double value)
        {
            value = 0;
            if (input == null || input.Length > 200) return false;
            bool digit = false;
            foreach (char ch in input)
                if (char.IsDigit(ch)) { digit = true; break; }
            if (!digit) return false;

            double plain;
            if (double.TryParse(Normalize(input), NumberStyles.Float, CultureInfo.InvariantCulture, out plain))
                return false;
            try
            {
                value = Evaluate(input, ans);
                return true;
            }
            catch (CalcException)
            {
                return false;
            }
        }

        public static double Evaluate(string input, double ans)
        {
            string t = Normalize(input);
            if (t.Length == 0) throw new CalcException("Nothing to calculate");

            Evaluator ev = new Evaluator(t, ans);
            double v = ev.Expr();
            ev.Skip();
            if (ev.pos < t.Length)
                throw new CalcException("Unexpected '" + t[ev.pos] + "'");
            if (double.IsNaN(v) || double.IsInfinity(v))
                throw new CalcException("Undefined");
            return v;
        }

        static string Normalize(string input)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char ch in input.Trim())
            {
                switch (ch)
                {
                    case ',':
                    case '$':
                    case '_':
                        continue;                      // 1,000 and $5 are fine
                    case '×':                     // multiplication sign
                    case '·':                     // middle dot
                        sb.Append('*');
                        break;
                    case '÷':                     // division sign
                        sb.Append('/');
                        break;
                    case '−':                     // minus sign
                    case '–':                     // en dash
                        sb.Append('-');
                        break;
                    case 'π':                     // pi
                        sb.Append(" pi ");
                        break;
                    default:
                        sb.Append(char.ToLowerInvariant(ch));
                        break;
                }
            }
            string t = sb.ToString().Trim();
            while (t.StartsWith("=")) t = t.Substring(1).TrimStart();
            while (t.EndsWith("=")) t = t.Substring(0, t.Length - 1).TrimEnd();
            return t;
        }

        void Skip()
        {
            while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
        }

        char Peek()
        {
            Skip();
            return pos < s.Length ? s[pos] : '\0';
        }

        bool PeekWord(string w)
        {
            Skip();
            if (pos + w.Length > s.Length) return false;
            if (string.CompareOrdinal(s, pos, w, 0, w.Length) != 0) return false;
            int end = pos + w.Length;
            return end >= s.Length || !char.IsLetter(s[end]);
        }

        // expr := term (('+' | '-') term)*
        double Expr()
        {
            double v = Term();
            while (true)
            {
                char c = Peek();
                if (c != '+' && c != '-') break;
                pos++;
                double r = Term();
                if (termIsPercent) r = v * r;          // 200 + 10%  ->  220
                v = c == '+' ? v + r : v - r;
            }
            return v;
        }

        // term := unary (('*' | '/' | '%' | 'x' | 'of' | 'mod') unary | implicit)*
        double Term()
        {
            double v = Unary();
            bool pct = lastPercent;
            bool single = true;
            while (true)
            {
                char c = Peek();
                if (c == '*') { pos++; v *= Unary(); }
                else if (c == '/') { pos++; v /= Divisor(); }
                else if (c == '%') { pos++; v %= Divisor(); }
                else if (PeekWord("x")) { pos += 1; v *= Unary(); }
                else if (PeekWord("of")) { pos += 2; v *= Unary(); }
                else if (PeekWord("mod")) { pos += 3; v %= Divisor(); }
                else if (c == '(' || char.IsLetter(c)) { v *= Unary(); }   // 2(3+4), 2pi
                else break;
                single = false;
            }
            termIsPercent = single && pct;
            return v;
        }

        double Divisor()
        {
            double r = Unary();
            if (r == 0) throw new CalcException("Can't divide by zero");
            return r;
        }

        double Unary()
        {
            char c = Peek();
            if (c == '-') { pos++; return -Unary(); }
            if (c == '+') { pos++; return Unary(); }
            return Power();
        }

        // power := postfix (('^' | '**') unary)?
        double Power()
        {
            double b = Postfix();
            char c = Peek();
            bool star2 = c == '*' && pos + 1 < s.Length && s[pos + 1] == '*';
            if (c == '^' || star2)
            {
                pos += star2 ? 2 : 1;
                double e = Unary();
                lastPercent = false;
                return Math.Pow(b, e);
            }
            return b;
        }

        // postfix := primary ('!' | '%')*
        double Postfix()
        {
            double v = Primary();
            lastPercent = false;
            while (true)
            {
                char c = Peek();
                if (c == '!')
                {
                    pos++;
                    v = Factorial(v);
                    lastPercent = false;
                }
                else if (c == '%')
                {
                    // "10 % 3" is a remainder, "10%" is a percentage.
                    int save = pos;
                    pos++;
                    char n = Peek();
                    if (char.IsDigit(n) || n == '(' || n == '.') { pos = save; break; }
                    v /= 100;
                    lastPercent = true;
                }
                else break;
            }
            return v;
        }

        double Primary()
        {
            char c = Peek();
            if (c == '\0') throw new CalcException("Unfinished");
            if (c == '(')
            {
                pos++;
                double v = Expr();
                char close = Peek();
                if (close == ')') pos++;
                else if (close != '\0') throw new CalcException("Missing )");
                return v;                              // a missing ")" at the end is fine
            }
            if (char.IsDigit(c) || c == '.') return Number();
            if (char.IsLetter(c))
            {
                int start = pos;
                while (pos < s.Length && char.IsLetter(s[pos])) pos++;
                string name = s.Substring(start, pos - start);
                switch (name)
                {
                    case "pi": return Math.PI;
                    case "tau": return 2 * Math.PI;
                    case "e": return Math.E;
                    case "ans": return ans;
                }
                if (!IsFunction(name)) throw new CalcException("Unknown: " + name);
                double a = Peek() == '(' ? Primary() : Unary();
                return Apply(name, a);
            }
            throw new CalcException("Unexpected '" + c + "'");
        }

        static bool IsFunction(string name)
        {
            switch (name)
            {
                case "sqrt": case "cbrt": case "abs": case "exp":
                case "sin": case "cos": case "tan":
                case "asin": case "acos": case "atan":
                case "ln": case "log":
                case "round": case "floor": case "ceil":
                    return true;
            }
            return false;
        }

        static double Apply(string name, double a)
        {
            switch (name)
            {
                case "sqrt": return Math.Sqrt(a);
                case "cbrt": return a < 0 ? -Math.Pow(-a, 1.0 / 3) : Math.Pow(a, 1.0 / 3);
                case "abs": return Math.Abs(a);
                case "exp": return Math.Exp(a);
                case "sin": return Math.Sin(a);
                case "cos": return Math.Cos(a);
                case "tan": return Math.Tan(a);
                case "asin": return Math.Asin(a);
                case "acos": return Math.Acos(a);
                case "atan": return Math.Atan(a);
                case "ln": return Math.Log(a);
                case "log": return Math.Log10(a);
                case "round": return Math.Round(a, MidpointRounding.AwayFromZero);
                case "floor": return Math.Floor(a);
                default: return Math.Ceiling(a);
            }
        }

        double Number()
        {
            int start = pos;
            while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.')) pos++;
            if (pos < s.Length && s[pos] == 'e')       // 2e3, but not "2e" (2 times e)
            {
                int p = pos + 1;
                if (p < s.Length && (s[p] == '+' || s[p] == '-')) p++;
                if (p < s.Length && char.IsDigit(s[p]))
                {
                    while (p < s.Length && char.IsDigit(s[p])) p++;
                    pos = p;
                }
            }
            double v;
            string text = s.Substring(start, pos - start);
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                throw new CalcException("Bad number: " + text);
            return v;
        }

        static double Factorial(double v)
        {
            if (v < 0 || v != Math.Floor(v) || v > 170)
                throw new CalcException("Factorial needs a whole number from 0 to 170");
            double r = 1;
            for (int i = 2; i <= (int)v; i++) r *= i;
            return r;
        }

        // 12 significant digits, so 0.1 + 0.2 shows as 0.3.
        public static string Format(double v, bool grouping)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            if (v == 0) return "0";
            double a = Math.Abs(v);
            // Whole numbers a double holds exactly are shown in full, not rounded.
            if (v == Math.Floor(v) && a < 9e15) return ((long)v).ToString(grouping ? "#,##0" : "0", inv);
            if (a >= 1e15 || a < 1e-9) return v.ToString("0.#########E+0", inv);
            double r = double.Parse(v.ToString("G12", inv), NumberStyles.Float, inv);
            int intDigits = a >= 1 ? (int)Math.Floor(Math.Log10(a)) + 1 : 1;
            int dec = a >= 1 ? Math.Max(0, 12 - intDigits) : 15;
            string fmt = (grouping ? "#,##0" : "0") + (dec > 0 ? "." + new string('#', dec) : "");
            string text = r.ToString(fmt, inv);
            return text == "-0" ? "0" : text;
        }
    }

    // ------------------------------------------------------------------
    // Windows plumbing
    // ------------------------------------------------------------------

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        public const byte VK_C = 0x43;

        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")]
        public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("advapi32.dll")]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")]
        static extern bool GetTokenInformation(IntPtr token, int infoClass, out uint info, int length, out int returned);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        // True when Windows lets this program draw above the search panel. That needs
        // the signed copy in Program Files (see install-inside.ps1).
        public static bool HasUiAccess()
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x0008, out token)) return false;   // TOKEN_QUERY
            try
            {
                uint value;
                int length;
                return GetTokenInformation(token, 26, out value, 4, out length) && value != 0;   // TokenUIAccess
            }
            finally
            {
                CloseHandle(token);
            }
        }

        public static void Tap(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 2, UIntPtr.Zero);       // 2 = key up
        }
    }

    static class Log
    {
        static volatile bool Enabled;
        static readonly object gate = new object();
        static readonly string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickCalc");
        static readonly string path = Path.Combine(folder, "debug.log");

        // Logging is on while a file named debug.on exists in %LOCALAPPDATA%\QuickCalc.
        // Checked each time search opens, so no restart is needed.
        public static void Refresh()
        {
            Enabled = File.Exists(Path.Combine(folder, "debug.on"));
        }

        public static void Write(string line)
        {
            if (!Enabled) return;
            lock (gate)
            {
                try
                {
                    File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + Environment.NewLine);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    // Finds the Windows search panel and reads the text typed into it.
    sealed class SearchReader
    {
        // Whether a process is the search panel, remembered only briefly: Windows reuses
        // process numbers, so an old answer can be about a different program.
        struct Seen
        {
            public bool IsSearch;
            public int Tick;
        }

        const uint RecheckMs = 3000;
        static readonly Dictionary<uint, Seen> seen = new Dictionary<uint, Seen>();

        // The pane's placement numbers are for the Windows 10 search panel. Windows 11
        // (build 22000 and up) lays its panel out differently.
        public static readonly bool Windows10Panel = WindowsBuild() < 22000;

        AutomationElement cachedEdit;
        IntPtr cachedFor;
        int lastScan;
        bool scanned;
        bool described;

        static int WindowsBuild()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    int build;
                    object v = k == null ? null : k.GetValue("CurrentBuildNumber");
                    return v != null && int.TryParse(v.ToString(), out build) ? build : 0;
                }
            }
            catch (System.Security.SecurityException)
            {
                return 0;
            }
        }

        public static bool IsSearchWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return false;
            lock (seen)
            {
                Seen s;
                int now = Environment.TickCount;
                // The uint cast keeps the elapsed time right when TickCount wraps around.
                if (seen.TryGetValue(pid, out s) && (uint)unchecked(now - s.Tick) < RecheckMs) return s.IsSearch;
                if (seen.Count > 300) seen.Clear();
                string name = "";
                try
                {
                    using (Process p = Process.GetProcessById((int)pid)) name = p.ProcessName;
                }
                catch (ArgumentException) { }          // the process just exited
                catch (InvalidOperationException) { }
                // SearchApp: Windows 10. SearchUI: older Windows 10. SearchHost: Windows 11.
                s.IsSearch = name.Equals("SearchApp", StringComparison.OrdinalIgnoreCase)
                          || name.Equals("SearchUI", StringComparison.OrdinalIgnoreCase)
                          || name.Equals("SearchHost", StringComparison.OrdinalIgnoreCase);
                s.Tick = now;
                seen[pid] = s;
                return s.IsSearch;
            }
        }

        public void Reset()
        {
            cachedEdit = null;
            described = false;
        }

        // Returns null when the text can't be read.
        public string Read(IntPtr searchWindow)
        {
            try
            {
                // While you type, keyboard focus is in the search box.
                AutomationElement focused = AutomationElement.FocusedElement;
                if (!described && focused != null)
                {
                    described = true;
                    AutomationElement.AutomationElementInformation i = focused.Current;
                    Log.Write("focused element: type=" + i.ControlType.ProgrammaticName + " class=" + i.ClassName +
                              " id=" + i.AutomationId + " name=" + i.Name);
                }
                string text = ValueOf(focused);
                if (text != null) return text;

                // Otherwise look for the box inside the panel (slow, so not on every pass).
                if ((cachedEdit == null || cachedFor != searchWindow) &&
                    (!scanned || (uint)unchecked(Environment.TickCount - lastScan) >= 1000))
                {
                    scanned = true;
                    lastScan = Environment.TickCount;
                    cachedFor = searchWindow;
                    cachedEdit = AutomationElement.FromHandle(searchWindow).FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                    Log.Write("panel scan: " + (cachedEdit == null ? "no text box found" : "found a text box"));
                }
                return ValueOf(cachedEdit);
            }
            catch (Exception ex)
            {
                // UI Automation throws many unrelated types when the panel is closing
                // or busy; all of them mean "couldn't read it this time".
                cachedEdit = null;
                Log.Write("read failed: " + ex.GetType().Name + ": " + ex.Message);
                return null;
            }
        }

        static string ValueOf(AutomationElement el)
        {
            if (el == null) return null;
            if (el.Current.ControlType != ControlType.Edit) return null;
            object pattern;
            if (!el.TryGetCurrentPattern(ValuePattern.Pattern, out pattern)) return null;
            return ((ValuePattern)pattern).Current.Value;
        }
    }

    // The answer pane itself (classes SelectableText and AnswerCard) is in AnswerPane.cs.

    // ------------------------------------------------------------------
    // Entry point
    // ------------------------------------------------------------------

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
#if CONSOLE
            // Test build: print the answer for each argument.
            foreach (string a in args)
            {
                double v;
                bool shown = Evaluator.TryAnswer(a, 7, out v);
                string detail;
                try { detail = Evaluator.Format(Evaluator.Evaluate(a, 7), false); }
                catch (CalcException ex) { detail = "ERROR " + ex.Message; }
                Console.WriteLine((shown ? "show  " : "skip  ") + a + " => " + detail);
            }
            return 0;
#else
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // QuickCalc.exe --snapshot out.png "45*12": save a picture of the card and exit.
            if (args.Length >= 3 && args[0] == "--snapshot")
            {
                using (AnswerCard card = new AnswerCard(true))
                {
                    card.SetAnswer(Evaluator.Evaluate(args[2], 0));
                    card.ShowAnswer(new Rectangle(-6000, -6000, 0, 0), args[2]);
                    card.Location = new Point(-6000, -6000);
                    Application.DoEvents();
                    using (Bitmap b = new Bitmap(card.Width, card.Height))
                    {
                        card.DrawToBitmap(b, new Rectangle(0, 0, card.Width, card.Height));
                        b.Save(args[1], ImageFormat.Png);
                    }
                }
                return 0;
            }

            Log.Refresh();
            // --test lets a second copy run next to the installed one while developing.
            bool test = Array.IndexOf(args, "--test") >= 0;
            bool first;
            using (Mutex mutex = new Mutex(true, test ? "QuickCalc.Test" : "QuickCalc.SingleInstance", out first))
            {
                if (!first) return 0;                  // already running
                AnswerCard card = new AnswerCard(false);
                IntPtr handle = card.Handle;           // create the window so the watcher can post to it
                Log.Write("started, UI access: " + Native.HasUiAccess());
                card.StartWatching();
                Application.Run();
                GC.KeepAlive(mutex);
            }
            return 0;
#endif
        }
    }
}
