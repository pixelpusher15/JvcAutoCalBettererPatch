using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ArgyllSensorBridge
{
    public enum PromptIcon { None, Information, Warning, Error }

    /// <summary>One dialog on screen, which any thread can close.</summary>
    internal sealed class OpenPrompt
    {
        private volatile Form _form;
        private volatile bool _closed;

        public void Attach(Form form)
        {
            // Closed before its window existed: close it as soon as it shows.
            form.Shown += (s, e) => { if (_closed) form.Close(); };
            _form = form;
        }

        public void Close()
        {
            _closed = true;
            var form = _form;
            try
            {
                if (form != null && form.IsHandleCreated)
                    form.BeginInvoke((Action)form.Close);
            }
            catch (InvalidOperationException) { /* it just closed */ }
        }
    }

    /// <summary>Dialogs that belong to one piece of work. Closing the group closes them, and no more will open.</summary>
    public sealed class PromptGroup
    {
        private readonly List<OpenPrompt> _open = new List<OpenPrompt>();
        private bool _closed;

        internal bool Add(OpenPrompt prompt)
        {
            lock (_open)
            {
                if (_closed) return false;
                _open.Add(prompt);
                return true;
            }
        }

        internal void Remove(OpenPrompt prompt)
        {
            lock (_open)
                _open.Remove(prompt);
        }

        /// <summary>Closes the ones that are open now; later ones still open. Doesn't wait, so it's safe from any thread.</summary>
        internal void Dismiss()
        {
            lock (_open)
                foreach (var prompt in _open)
                    prompt.Close();
        }

        /// <summary>Doesn't wait for them to close, so it's safe from any thread.</summary>
        public void Close()
        {
            lock (_open)
            {
                _closed = true;
                foreach (var prompt in _open)
                    prompt.Close();
            }
        }
    }

    /// <summary>
    /// Every dialog in the bridge and the patcher, laid out the way the Windows guidelines describe: a short title,
    /// a main instruction that says what happened or what to do (no ending period), an optional line of detail, and
    /// buttons that say what they do. The last button is the one that changes nothing (Cancel, Don't Save, OK), and Esc
    /// clicks it.
    /// </summary>
    public static class Prompt
    {
        /// <summary>Runs <paramref name="show"/> once <paramref name="form"/> is on screen. Call it on the form's thread, before it shows.</summary>
        internal static void WhenShown(Form form, Action show)
        {
            EventHandler shown = null;
            shown = (s, e) =>
            {
                form.Shown -= shown;
                form.BeginInvoke((Action)(() => { if (!form.IsDisposed) show(); }));
            };
            form.Shown += shown;
        }

        /// <summary>
        /// Shows the dialog and returns the index of the button clicked, or -1 if it was closed. With no owner (AutoCal's
        /// measuring thread has no window) it's shown on top of every window: on this thread if it's one that runs
        /// windows, so AutoCal keeps drawing behind it, or else on its own thread.
        /// </summary>
        /// <param name="defaultButton">The button Enter clicks.</param>
        public static int Show(IWin32Window owner, string title, string instruction, string details, PromptIcon icon,
            int defaultButton, params string[] buttons) =>
            ShowIn(null, owner, title, instruction, details, icon, defaultButton, buttons);

        /// <summary>
        /// The same, as part of <paramref name="group"/>: closing the group closes the dialog, which then returns -1.
        /// </summary>
        public static int ShowIn(PromptGroup group, IWin32Window owner, string title, string instruction, string details,
            PromptIcon icon, int defaultButton, params string[] buttons)
        {
            if (buttons == null || buttons.Length == 0)
                buttons = new[] { "OK" };

            var open = new OpenPrompt();
            if (group != null && !group.Add(open))
                return -1;
            var busy = _busy;
            busy?.Pause();
            try
            {
                return ShowOnTopOrOwned(open, owner, title, instruction, details, icon, defaultButton, buttons);
            }
            finally
            {
                busy?.Resume();
                group?.Remove(open);
            }
        }

        private static int ShowOnTopOrOwned(OpenPrompt open, IWin32Window owner, string title, string instruction,
            string details, PromptIcon icon, int defaultButton, string[] buttons)
        {
            if (owner != null || Application.MessageLoop)
                return ShowOn(open, owner, title, instruction, details, icon, defaultButton, buttons);

            int result = -1;
            bool answered = false;
            var t = new Thread(() => result = ShowOn(open, null, title, instruction, details, icon, defaultButton, buttons));
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            try
            {
                t.Start();
                t.Join();
                answered = true;
                return result;
            }
            finally
            {
                // AutoCal aborts its measuring thread when the user leaves the page. Nobody is waiting for the answer
                // then, so don't leave the dialog up with buttons that do nothing.
                if (!answered)
                    open.Close();
            }
        }

        /// <summary>An error or notice with a single OK button.</summary>
        public static void Tell(IWin32Window owner, string title, string instruction, string details = null,
            PromptIcon icon = PromptIcon.Warning) =>
            Show(owner, title, instruction, details, icon, 0, "OK");

        /// <summary>A question with one action and Cancel; true for the action.</summary>
        public static bool Confirm(IWin32Window owner, string title, string instruction, string details, string action,
            PromptIcon icon = PromptIcon.None) =>
            Show(owner, title, instruction, details, icon, 0, action, "Cancel") == 0;

        private static int ShowOn(OpenPrompt open, IWin32Window owner, string title, string instruction, string details,
            PromptIcon icon, int defaultButton, string[] buttons)
        {
            try
            {
                using (var dlg = Build(owner == null, title, instruction, details, icon, defaultButton, buttons, out var result))
                {
                    open.Attach(dlg);
                    if (owner != null && !(owner is Control c && c.IsDisposed))
                        dlg.ShowDialog(owner);
                    else
                        dlg.ShowDialog();
                    return result();
                }
            }
            catch (Exception ex)
            {
                // Never let a dialog failure decide for the user: ask with a plain message box instead.
                System.Diagnostics.Trace.WriteLine("Prompt failed: " + ex);
                var text = string.IsNullOrEmpty(details) ? instruction : instruction + "\n\n" + details;
                return Fallback(title, text, buttons);
            }
        }

        private static Form Build(bool topmost, string title, string instruction, string details, PromptIcon icon,
            int defaultButton, string[] buttons, out Func<int> result)
        {
            int chosen = -1;
            result = () => chosen;

            var dlg = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = topmost,
                StartPosition = topmost ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
                Font = new Font("Segoe UI", 9f),
                AutoScaleMode = AutoScaleMode.Dpi,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(16)
            };

            var body = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
            var image = IconFor(icon);
            if (image != null)
            {
                body.Controls.Add(new PictureBox
                {
                    Image = image.ToBitmap(),
                    SizeMode = PictureBoxSizeMode.AutoSize,
                    Margin = new Padding(0, 2, 12, 0)
                }, 0, 0);
            }

            var text = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0)
            };
            text.Controls.Add(new Label
            {
                Text = instruction,
                AutoSize = true,
                MaximumSize = new Size(420, 0),
                Font = new Font("Segoe UI", 12f),
                ForeColor = Color.FromArgb(0, 51, 153),
                Margin = new Padding(0, 0, 0, string.IsNullOrEmpty(details) ? 4 : 8)
            });
            if (!string.IsNullOrEmpty(details))
            {
                text.Controls.Add(new Label
                {
                    Text = details,
                    AutoSize = true,
                    MaximumSize = new Size(420, 0),
                    Margin = new Padding(0)
                });
            }
            body.Controls.Add(text, 1, 0);

            var row = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 18, 0, 0)
            };
            Button defaultBtn = null;
            // Right to left: add the last button first so they read in order.
            for (int i = buttons.Length - 1; i >= 0; i--)
            {
                int index = i;
                var b = new Button
                {
                    Text = buttons[i],
                    TabIndex = i,
                    AutoSize = true,
                    MinimumSize = new Size(80, 0),
                    Padding = new Padding(8, 2, 8, 2)
                };
                b.Click += (s, e) => { chosen = index; dlg.Close(); };
                row.Controls.Add(b);
                if (i == defaultButton)
                {
                    dlg.AcceptButton = b;
                    defaultBtn = b;
                }
                if (i == buttons.Length - 1)
                    dlg.CancelButton = b;
            }

            var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
            layout.Controls.Add(body);
            layout.Controls.Add(row);
            dlg.Controls.Add(layout);
            dlg.Shown += (s, e) =>
            {
                dlg.Activate();
                // Only now: set before the window is showing, Windows drops it when another program is in front, and the
                // dialog opens hidden behind that program.
                if (topmost)
                    dlg.TopMost = true;
                defaultBtn?.Focus();
            };
            return dlg;
        }

        private static volatile BusyWindow _busy;

        /// <summary>
        /// Shows a small window with a moving bar until it's disposed, for work that blocks the calling thread. It has
        /// its own thread, so it keeps moving, and it only appears once the work has taken a second. It hides while a
        /// dialog is up.
        /// </summary>
        public static IDisposable Busy(string title, string instruction, string details)
        {
            try
            {
                return _busy = new BusyWindow(title, instruction, details);
            }
            catch (Exception ex)
            {
                // The work matters more than the window.
                System.Diagnostics.Trace.WriteLine("Busy window failed: " + ex);
                return null;
            }
        }

        private sealed class BusyWindow : IDisposable
        {
            private const int DelayMs = 1000;
            private readonly ManualResetEvent _ready = new ManualResetEvent(false);
            private Form _form;
            private System.Windows.Forms.Timer _delay;

            public BusyWindow(string title, string instruction, string details)
            {
                var t = new Thread(() =>
                {
                    try
                    {
                        using (_form = BuildBusy(title, instruction, details))
                        using (_delay = new System.Windows.Forms.Timer { Interval = DelayMs })
                        {
                            _delay.Tick += (s, e) =>
                            {
                                _delay.Stop();
                                _form.Show();
                                // Not Form.TopMost: setting that takes the keyboard from AutoCal.
                                SetWindowPos(_form.Handle, HWND_TOPMOST, 0, 0, 0, 0,
                                    SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
                            };
                            var handle = _form.Handle; // so Pause and Dispose can reach it before it's shown
                            _delay.Start();
                            _ready.Set();
                            Application.Run();
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Trace.WriteLine("Busy window failed: " + ex);
                        _ready.Set();
                    }
                });
                t.SetApartmentState(ApartmentState.STA);
                t.IsBackground = true;
                t.Start();
                _ready.WaitOne(2000);
            }

            public void Pause() => OnForm(() => { _delay.Stop(); _form.Hide(); });

            public void Resume() => OnForm(() => _delay.Start());

            public void Dispose()
            {
                if (_busy == this)
                    _busy = null;
                OnForm(() => { _delay.Stop(); _form.Hide(); Application.ExitThread(); });
            }

            private void OnForm(Action action)
            {
                try
                {
                    // Never wait long: this window must not be what holds up the connection.
                    _form.BeginInvoke(action).AsyncWaitHandle.WaitOne(1000);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.WriteLine("Busy window: " + ex.Message);
                }
            }
        }

        /// <summary>A window that appears without taking the keyboard from the program behind it.</summary>
        private sealed class QuietForm : Form
        {
            protected override bool ShowWithoutActivation => true;
        }

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        private static Form BuildBusy(string title, string instruction, string details)
        {
            var form = new QuietForm
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                ControlBox = false,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterScreen,
                Font = new Font("Segoe UI", 9f),
                AutoScaleMode = AutoScaleMode.Dpi,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(16)
            };
            var text = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Dock = DockStyle.Fill
            };
            text.Controls.Add(new Label
            {
                Text = instruction,
                AutoSize = true,
                Font = new Font("Segoe UI", 12f),
                ForeColor = Color.FromArgb(0, 51, 153),
                Margin = new Padding(0, 0, 0, 8)
            });
            text.Controls.Add(new Label { Text = details, AutoSize = true, Margin = new Padding(0) });
            text.Controls.Add(new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                Size = new Size(320, 14),
                Margin = new Padding(0, 14, 0, 0)
            });
            form.Controls.Add(text);
            return form;
        }

        private static Icon IconFor(PromptIcon icon)
        {
            switch (icon)
            {
                case PromptIcon.Information: return SystemIcons.Information;
                case PromptIcon.Warning: return SystemIcons.Warning;
                case PromptIcon.Error: return SystemIcons.Error;
                default: return null;
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        /// <summary>The same question as a message box: Yes is the first button, No the second, Cancel the last.</summary>
        private static int Fallback(string title, string text, string[] buttons)
        {
            const uint MB_OK = 0x0, MB_YESNOCANCEL = 0x3, MB_YESNO = 0x4, MB_ICONWARNING = 0x30, MB_SYSTEMMODAL = 0x1000;
            const int IDYES = 6, IDNO = 7;
            if (buttons.Length == 1)
            {
                MessageBoxW(IntPtr.Zero, text, title, MB_OK | MB_ICONWARNING | MB_SYSTEMMODAL);
                return 0;
            }
            bool three = buttons.Length >= 3;
            var legend = three
                ? $"\n\nYes: {buttons[0]}    No: {buttons[1]}    Cancel: {buttons[buttons.Length - 1]}"
                : $"\n\nYes: {buttons[0]}    No: {buttons[1]}";
            int r = MessageBoxW(IntPtr.Zero, text + legend, title,
                (three ? MB_YESNOCANCEL : MB_YESNO) | MB_ICONWARNING | MB_SYSTEMMODAL);
            if (r == IDYES) return 0;
            if (r == IDNO) return 1;
            return buttons.Length - 1;
        }
    }
}
