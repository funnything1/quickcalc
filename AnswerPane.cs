// QuickCalc's answer pane: what you see in the Windows search panel.
// Plain ASCII and C# 5 only (see QuickCalc.cs).

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace QuickCalc
{
    // One line of text that can be selected with the mouse, like text on a web page.
    // (A real text box would need keyboard focus, and focus has to stay in the search box.)
    sealed class SelectableText : Control
    {
        const TextFormatFlags Flags =
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        int[] edges = new int[1];      // x position of each character boundary
        int anchor, caret;             // the selection runs between these two boundaries
        bool dragging;

        public event EventHandler SelectionChanged;
        public event EventHandler DragStarted;

        public SelectableText()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.IBeam;
        }

        public void SetText(string text, Font font)
        {
            Font = font;
            Text = text;
            edges = new int[text.Length + 1];
            Size unlimited = new Size(int.MaxValue, int.MaxValue);
            for (int i = 1; i <= text.Length; i++)
                edges[i] = TextRenderer.MeasureText(text.Substring(0, i), font, unlimited, Flags).Width;
            Size = new Size(edges[text.Length] + 1, font.Height);
            SetSelection(0, 0);
        }

        public string SelectedText
        {
            get { return Text.Substring(Math.Min(anchor, caret), Math.Abs(anchor - caret)); }
        }

        public void SetSelection(int from, int to)
        {
            anchor = from;
            caret = to;
            Invalidate();
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        public void SelectAll()
        {
            SetSelection(0, Text.Length);
        }

        int IndexAt(int x)
        {
            int best = 0;
            for (int i = 1; i < edges.Length; i++)
                if (Math.Abs(edges[i] - x) < Math.Abs(edges[best] - x)) best = i;
            return best;
        }

        // A drag selects text. The pane also calls these, so a drag that starts just
        // outside the text (x is relative to this control) still selects.
        public void BeginDrag(int x)
        {
            dragging = true;
            anchor = caret = IndexAt(x);
            Invalidate();
            if (DragStarted != null) DragStarted(this, EventArgs.Empty);
        }

        public void DragTo(int x)
        {
            if (!dragging) return;
            int i = IndexAt(x);
            if (i == caret) return;
            caret = i;
            Invalidate();
        }

        public void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            SetSelection(anchor, caret);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) BeginDrag(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            DragTo(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            EndDrag();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            dragging = false;
            SelectAll();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            TextRenderer.DrawText(g, Text, Font, Point.Empty, ForeColor, Flags);
            int a = Math.Min(anchor, caret), b = Math.Max(anchor, caret);
            if (b <= a || b >= edges.Length) return;
            Rectangle sel = new Rectangle(edges[a], 0, edges[b] - edges[a], Height);
            g.FillRectangle(SystemBrushes.Highlight, sel);
            g.SetClip(sel);
            TextRenderer.DrawText(g, Text, Font, Point.Empty, SystemColors.HighlightText,
                Flags | TextFormatFlags.PreserveGraphicsClipping);
            g.ResetClip();
        }
    }

    // Covers the right-hand pane of the search panel (where the preview and the old web
    // answers go) with the calculation and its answer, laid out like a native preview.
    // The equation and the answer can each be selected with the mouse and copied with
    // Ctrl+C or right-click, and there is a Copy row underneath for the answer.
    sealed class AnswerCard : Form
    {
        const int WM_HOTKEY = 0x0312;
        const int KeyCopy = 1;
        const TextFormatFlags RowText = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        readonly bool uiAccess = Native.HasUiAccess();
        readonly SelectableText echo = new SelectableText();      // the equation, e.g. "45 x 12 ="
        readonly SelectableText result = new SelectableText();    // the answer
        readonly System.Windows.Forms.Timer copiedTimer = new System.Windows.Forms.Timer();
        readonly SearchReader reader = new SearchReader();
        readonly Font echoFont = new Font("Segoe UI", 11f);
        readonly Font actionFont = new Font("Segoe UI", 10f);
        readonly Font iconFont = new Font("Segoe MDL2 Assets", 11f);
        readonly Font[] resultFonts =
        {
            new Font("Segoe UI", 28f), new Font("Segoe UI", 20f), new Font("Segoe UI", 14f), new Font("Segoe UI", 10f)
        };
        readonly bool snapshot;
        readonly float scale;

        Thread watcher;
        volatile bool running;
        bool keyOn;
        bool over;                     // drawn over the panel (true) or beside it (false)
        bool hover;                    // mouse is on the Copy row
        bool copied;                   // the Copy row is showing "Copied"
        Color gutter, cardColor, textColor, dimColor, lineColor, hoverColor;
        Rectangle card, action;
        int echoTop, lineTop;
        SelectableText dragTarget;     // the line a drag that began on empty space is selecting in
        double current;
        double lastAnswer;

        public AnswerCard(bool snapshot)
        {
            this.snapshot = snapshot;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "QuickCalc";
            DoubleBuffered = true;

            // Only one of the two lines holds a selection at a time.
            MouseEventHandler rightClick = delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Right) return;
                SelectableText line = (SelectableText)sender;
                if (line.SelectedText.Length == 0) line.SelectAll();
                Copy(line.SelectedText);
            };
            foreach (SelectableText line in new[] { echo, result })
            {
                SelectableText other = line == echo ? result : echo;
                Controls.Add(line);
                line.MouseDown += rightClick;
                line.DragStarted += delegate { other.SetSelection(0, 0); };
                line.SelectionChanged += delegate { OnSelectionChanged(); };
            }

            copiedTimer.Interval = 1200;
            copiedTimer.Tick += delegate
            {
                copiedTimer.Stop();
                copied = false;
                Invalidate(action);
            };
        }

        int S(int px)
        {
            return (int)Math.Round(px * scale);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // Tool window (not in Alt+Tab), always on top, never takes focus from search.
                cp.ExStyle |= 0x80 | 0x8 | 0x08000000;
                return cp;
            }
        }

        // ---- watching the search box (background thread) ----

        public void StartWatching()
        {
            running = true;
            watcher = new Thread(WatchLoop);
            watcher.IsBackground = true;
            watcher.Name = "QuickCalc search watcher";
            watcher.Start();
        }

        void WatchLoop()
        {
            const string Never = "\u0001";
            string sent = Never;                       // the text the pane was last told about
            bool wasSearch = false;
            while (running)
            {
                Thread.Sleep(wasSearch ? 50 : 120);
                IntPtr fg = Native.GetForegroundWindow();
                if (!SearchReader.IsSearchWindow(fg))
                {
                    if (wasSearch)
                    {
                        wasSearch = false;
                        sent = Never;
                        reader.Reset();
                        Log.Write("search closed");
                        Post(delegate { HideCard(); });
                    }
                    continue;
                }

                Native.RECT r;
                Native.GetWindowRect(fg, out r);
                if (!wasSearch)
                {
                    wasSearch = true;
                    Log.Refresh();
                    Log.Write("search opened at " + r.Left + "," + r.Top + " - " + r.Right + "," + r.Bottom);
                }

                string text = reader.Read(fg);
                if (text == sent) continue;
                sent = text;
                Log.Write("text: " + (text == null ? "(unreadable)" : "\"" + text + "\""));
                Rectangle panel = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                Post(delegate { OnSearchText(text, panel); });
            }
        }

        void Post(MethodInvoker action)
        {
            try
            {
                BeginInvoke(action);
            }
            catch (InvalidOperationException) { }      // shutting down
        }

        // ---- showing the answer (UI thread) ----

        void OnSearchText(string text, Rectangle panel)
        {
            double v;
            if (Evaluator.TryAnswer(text, lastAnswer, out v))
            {
                current = v;
                ShowAnswer(panel, text);
            }
            else HideCard();
        }

        public void SetAnswer(double value)
        {
            current = value;
        }

        public void ShowAnswer(Rectangle panel, string typed)
        {
            ApplyTheme();

            // With UI access the pane is drawn over the panel's own right-hand pane.
            // Without it Windows hides anything placed there, so it goes beside the panel
            // (also on Windows 11, whose panel these numbers don't fit).
            // The numbers are the Windows 10 search panel's layout at 100% scaling:
            // 784 wide, list 344, header 52, search box 40.
            over = uiAccess && SearchReader.Windows10Panel && panel.Width >= S(600);
            Rectangle bounds;
            if (over)
            {
                bounds = Rectangle.FromLTRB(panel.Left + panel.Width * 344 / 784, panel.Top + S(52),
                                            panel.Right, panel.Bottom - S(40));
            }
            else
            {
                Size size = new Size(S(440), S(250));
                bounds = new Rectangle(Place(panel, size), size);
            }
            Bounds = bounds;

            card = Rectangle.FromLTRB(S(12), S(8), bounds.Width - S(12), over ? bounds.Height : bounds.Height - S(8));
            echoTop = card.Top + S(56);
            lineTop = card.Top + S(180);
            action = new Rectangle(card.Left, lineTop + S(14), card.Width, S(32));

            string equation = Pretty(typed);
            echo.BackColor = cardColor;
            echo.ForeColor = dimColor;
            if (echo.Text != equation) echo.SetText(equation, echoFont);   // else keep the selection
            echo.Width = Math.Min(echo.Width, card.Width - S(32));         // a very long one is clipped
            echo.Location = new Point(card.Left + (card.Width - echo.Width) / 2, echoTop);

            // Largest font the answer fits in.
            string answer = Evaluator.Format(current, false);
            Font font = resultFonts[resultFonts.Length - 1];
            foreach (Font f in resultFonts)
            {
                if (TextRenderer.MeasureText(answer, f).Width > card.Width - S(32)) continue;
                font = f;
                break;
            }
            result.BackColor = cardColor;
            result.ForeColor = textColor;
            if (result.Text != answer || result.Font != font) result.SetText(answer, font);   // else keep the selection
            result.Location = new Point(card.Left + (card.Width - result.Width) / 2, echoTop + echoFont.Height + S(8));

            if (!Visible) Show();
            // Stay above normal windows without taking focus. 0x13 = no size, no move, no activate.
            Native.SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x13);
            Invalidate();
            Log.Write("pane " + answer + (over ? " inside" : " beside") + " at " + Bounds +
                      " result " + result.RectangleToScreen(result.ClientRectangle) +
                      " copyrow " + RectangleToScreen(action));
        }

        // "1,250*12" -> "1,250 x 12 =" with real multiplication and division signs.
        static string Pretty(string typed)
        {
            string t = typed.Trim().Trim('=').Trim();
            t = Regex.Replace(t, @"\s*\*\*\s*", "^");
            t = Regex.Replace(t, @"\s*\*\s*", " × ");
            t = Regex.Replace(t, @"\s*/\s*", " ÷ ");
            t = Regex.Replace(t, @"\s*\+\s*", " + ");
            return t + " =";
        }

        // Colours of the search panel's preview pane, which follows the Windows light/dark mode.
        void ApplyTheme()
        {
            bool light = false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                    light = v is int && (int)v == 1;
                }
            }
            catch (System.Security.SecurityException) { }
            gutter = light ? Color.FromArgb(230, 230, 230) : Color.FromArgb(25, 25, 25);
            cardColor = light ? Color.FromArgb(243, 243, 243) : Color.FromArgb(17, 17, 17);
            textColor = light ? Color.Black : Color.White;
            dimColor = light ? Color.FromArgb(96, 96, 96) : Color.FromArgb(190, 190, 190);
            lineColor = light ? Color.FromArgb(150, 150, 150) : Color.FromArgb(160, 160, 160);
            hoverColor = light ? Color.FromArgb(218, 218, 218) : Color.FromArgb(51, 51, 51);
        }

        // Where to put the pane when it can't go over the panel: against the panel's edge.
        Point Place(Rectangle panel, Size size)
        {
            Rectangle area = Screen.FromRectangle(panel).WorkingArea;
            int gap = S(2);
            int top = Math.Max(area.Top, Math.Min(panel.Top, area.Bottom - size.Height));
            if (panel.Width > 0 && panel.Right + gap + size.Width <= area.Right)
                return new Point(panel.Right + gap, top);                       // right of the panel
            if (panel.Width > 0 && panel.Left - gap - size.Width >= area.Left)
                return new Point(panel.Left - gap - size.Width, top);           // left of it
            if (panel.Height > 0 && panel.Top - gap - size.Height >= area.Top)
                return new Point(Math.Max(area.Left, panel.Left), panel.Top - gap - size.Height);   // above it
            return new Point(area.Left + (area.Width - size.Width) / 2, area.Top + S(10));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(gutter);
            using (SolidBrush b = new SolidBrush(cardColor)) g.FillRectangle(b, card);

            using (SolidBrush b = new SolidBrush(lineColor)) g.FillRectangle(b, card.Left, lineTop, card.Width, S(2));

            if (hover)
                using (SolidBrush b = new SolidBrush(hoverColor)) g.FillRectangle(b, action);
            // Segoe MDL2 Assets icons: E8C8 = copy, E73E = check mark.
            TextRenderer.DrawText(g, copied ? "" : "", iconFont,
                new Rectangle(action.Left + S(24), action.Top, S(26), action.Height), textColor, RowText);
            TextRenderer.DrawText(g, copied ? "Copied" : "Copy", actionFont,
                new Rectangle(action.Left + S(52), action.Top, action.Width - S(60), action.Height), textColor, RowText);

            if (!over)
                using (Pen p = new Pen(Color.FromArgb(90, 90, 90)))
                    g.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        void HideCard()
        {
            if (Visible) Hide();
            echo.SetSelection(0, 0);
            result.SetSelection(0, 0);                 // also releases Ctrl+C
            copied = false;
            SetHover(false);
        }

        // ---- mouse ----

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (action.Contains(e.Location))
            {
                Copy(result.Text);
                return;
            }
            // A drag that starts on empty space selects in the nearer line; a plain
            // click there just clears the selection.
            dragTarget = e.Y < result.Top ? echo : result;
            dragTarget.BeginDrag(e.X - dragTarget.Left);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragTarget != null) dragTarget.DragTo(e.X - dragTarget.Left);
            SetHover(action.Contains(e.Location));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragTarget != null) dragTarget.EndDrag();
            dragTarget = null;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHover(false);
        }

        void SetHover(bool on)
        {
            if (hover == on) return;
            hover = on;
            Cursor = on ? Cursors.Hand : Cursors.Default;
            Invalidate(action);
        }

        // ---- copying ----

        string Selected()
        {
            return result.SelectedText.Length > 0 ? result.SelectedText : echo.SelectedText;
        }

        // Ctrl+C is taken over only while something in the pane is selected, because
        // the keyboard itself stays with the search box.
        void OnSelectionChanged()
        {
            string selected = Selected();
            if (selected.Length > 0 && Visible && !snapshot)
            {
                Log.Write("selected \"" + selected + "\"");
                RegisterKey();
            }
            else UnregisterKey();
        }

        void RegisterKey()
        {
            if (keyOn) return;
            bool ok = Native.RegisterHotKey(Handle, KeyCopy, 2, Native.VK_C);   // 2 = Ctrl
            keyOn = true;
            Log.Write("ctrl+c registered: " + ok);
        }

        void UnregisterKey()
        {
            if (!keyOn) return;
            Native.UnregisterHotKey(Handle, KeyCopy);
            keyOn = false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == KeyCopy)
            {
                if (!SearchReader.IsSearchWindow(Native.GetForegroundWindow()))
                {
                    // Search went away a moment ago: hand Ctrl+C back to whatever has focus.
                    HideCard();
                    Native.Tap(Native.VK_C);
                    return;
                }
                Copy(Selected());
                return;
            }
            base.WndProc(ref m);
        }

        void Copy(string text)
        {
            if (text.Length == 0) return;
            try
            {
                Clipboard.SetDataObject(text, true, 10, 50);
            }
            catch (ExternalException)
            {
                Log.Write("clipboard busy");
                return;
            }
            lastAnswer = current;
            Log.Write("copied " + text);
            copied = true;
            copiedTimer.Stop();
            copiedTimer.Start();
            Invalidate(action);
        }
    }
}
