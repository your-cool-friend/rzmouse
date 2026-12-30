// Tray app and settings window. "--tray" starts it hidden.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

static class TrayProgram
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains(RazerSoftware.OffArgument))
            return RazerSoftware.SwitchMachine(false);
        if (args.Contains(RazerSoftware.OnArgument))
            return RazerSoftware.SwitchMachine(true);

        bool tray = args.Contains(Installation.TrayArgument), updated = args.Contains(Installation.UpdatedArgument);
        bool restarted = args.Contains(Installation.RestartedArgument);
        if (restarted)
            Installation.WaitForOldVersion();
        else if (!updated && !args.Contains(Installation.HandedOverArgument) && Installation.HandOver(tray))
            return 0;

        bool first, restart, restartHidden;
        using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, Installation.RunningEvent, out first))
        {
            if (!first)
            {
                AllowSetForegroundWindow(-1);
                show.Set();
                return 0;
            }

            Installation.RememberPath();
            Task.Run(new Action(Installation.FinishUpdate));
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (MainForm form = new MainForm())
            {
                IntPtr handle = form.Handle; // BeginInvoke needs a handle even while hidden
                ThreadPool.RegisterWaitForSingleObject(show,
                    delegate { form.BeginInvoke(new Action(form.Open)); }, null, -1, false);
                if (!tray)
                    form.Open();
                if (updated || restarted)
                    form.ShowUpdated(updated ? "You can delete the file you downloaded." : "The update is installed.");
                Application.Run();
                restart = form.RestartRequested;
                restartHidden = form.RestartHidden;
            }
        }
        if (restart)
            Installation.Restart(restartHidden);
        return 0;
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();
}

sealed class MainForm : Form
{
    static readonly int[] Rates = { 125, 500, 1000, 2000, 4000, 8000 };
    static readonly int[] Presets = { 400, 800, 1600, 3200, 6400 }; // offered if the mouse has no stages

    // Set when an update replaced the program's file and the new version should start after this one closes.
    public bool RestartRequested, RestartHidden;

    const string UpdateHint = "Downloads and installs the newest version from GitHub.";

    readonly Label title, status, message, divider, razerStatus, razerMessage, updateMessage;
    readonly StatCard dpiCard, rateCard;
    readonly FlatButton[] dpiButtons = new FlatButton[Mouse.MaxStages];
    readonly DpiBox[] dpiBoxes = new DpiBox[Mouse.MaxStages]; // replace the buttons while editing
    readonly FlatButton[] rateButtons = new FlatButton[Rates.Length];
    readonly FlatButton edit, save, cancel, razerButton, uninstallButton, updateButton;
    readonly ToggleSwitch startup;
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer();
    readonly SemaphoreSlim mouseGate = new SemaphoreSlim(1); // one exchange with the mouse at a time
    MouseState shown; // null while disconnected
    bool editing, saving;
    bool razerOn;
    bool restoreFailed; // turning Razer's software back on was incomplete; offer it again
    bool razerBusy; // switching or uninstalling Razer's software

    public MainForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 628);
        Text = "Mouse settings";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = LoadIcon(SystemInformation.IconSize);

        Font heading = new Font("Segoe UI Semibold", 10.5f);
        title = AddLabel("Razer mouse", 17, 14, 250, 32, Theme.Text);
        title.Font = new Font("Segoe UI Semibold", 13f);
        title.AutoEllipsis = true;
        status = AddLabel("", 270, 14, 133, 32, Theme.Muted);
        status.TextAlign = ContentAlignment.MiddleRight;

        dpiCard = AddCard("Current DPI", 20);
        rateCard = AddCard("Current polling rate", 216);

        AddLabel("DPI", 17, 150, 200, 28, Theme.Text).Font = heading;
        edit = AddButton("Edit", 336, 150, 64, 28);
        edit.AccessibleName = "Edit DPI values";
        edit.Click += delegate { BeginEdit(0); };
        for (int i = 0; i < dpiButtons.Length; i++)
        {
            int index = i;
            dpiButtons[i] = AddButton("", 0, 186, 10, 38);
            dpiButtons[i].Click += delegate { ClickDpi(index); };
            DpiBox box = new DpiBox();
            box.SetBounds(0, 186, 10, 38);
            box.Input.AccessibleName = "DPI value " + (i + 1);
            box.Visible = false;
            dpiBoxes[i] = box;
            Controls.Add(box);
        }
        cancel = AddButton("Cancel", 264, 150, 64, 28);
        cancel.Visible = false;
        cancel.Click += delegate { EndEdit(); };
        save = AddButton("Save", 336, 150, 64, 28);
        save.Active = true;
        save.Visible = false;
        save.Click += delegate { SaveDpi(); };
        message = AddLabel("", 17, 228, 386, 38, Theme.Muted);

        AddLabel("Polling rate (Hz)", 17, 270, 200, 28, Theme.Text).Font = heading;
        for (int i = 0; i < rateButtons.Length; i++)
        {
            int hz = Rates[i];
            rateButtons[i] = AddButton(hz.ToString(), 0, 302, 10, 38);
            rateButtons[i].Click += delegate { Start(m => m.SetPoll(hz)); };
        }

        startup = new ToggleSwitch();
        startup.Text = "Start with Windows";
        startup.SetBounds(20, 356, 380, 32);
        Installation.RepairStartup();
        startup.Checked = Installation.StartsWithWindows();
        startup.CheckedChanged += delegate
        {
            if (startup.Checked != Installation.StartsWithWindows()) // not when Open refreshes it
                Installation.SetStartsWithWindows(startup.Checked);
        };
        Controls.Add(startup);

        divider = AddLabel("", 20, 402, 380, 1, Theme.Text);
        divider.BackColor = Theme.Hover;
        AddLabel("Razer's own software", 17, 414, 220, 28, Theme.Text).Font = heading;
        razerStatus = AddLabel("", 243, 414, 160, 28, Theme.Muted);
        razerStatus.TextAlign = ContentAlignment.MiddleRight;
        razerMessage = AddLabel("", 17, 442, 268, 42, Theme.Muted);
        razerButton = AddButton("Turn off", 296, 446, 104, 32);
        razerButton.Enabled = false;
        razerButton.Click += delegate { SwitchRazer(); };
        AddLabel("Or remove it from this PC for good.", 17, 490, 268, 32, Theme.Muted);
        uninstallButton = AddButton("Uninstall...", 296, 490, 104, 32);
        uninstallButton.Enabled = false;
        uninstallButton.Click += delegate { UninstallRazer(); };

        AddLabel("", 20, 538, 380, 1, Theme.Text).BackColor = Theme.Hover;
        AddLabel("Version " + Application.ProductVersion, 17, 550, 220, 28, Theme.Text).Font = heading;
        updateMessage = AddLabel(UpdateHint, 17, 578, 240, 38, Theme.Muted);
        updateButton = AddButton("Check for updates", 268, 570, 132, 32);
        updateButton.Click += delegate { UpdateApp(); };
        ResumeLayout(false);
        PerformAutoScale();
        Arrange(dpiButtons, dpiButtons.Length);
        Arrange(dpiBoxes, dpiBoxes.Length);
        ShowState(null);
        status.Text = "";

        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Renderer = new ToolStripProfessionalRenderer(new MenuColors());
        menu.ShowImageMargin = false;
        menu.Items.Add("Open", null, delegate { Open(); }).ForeColor = Theme.Text;
        menu.Items.Add("Exit", null, delegate { Application.Exit(); }).ForeColor = Theme.Text;

        tray = new NotifyIcon();
        tray.Icon = LoadIcon(SystemInformation.SmallIconSize);
        tray.Text = "Mouse settings";
        tray.ContextMenuStrip = menu;
        tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Open(); };
        tray.Visible = true;

        // Tracks the DPI button and unplugging, only while the window is visible.
        refresh.Interval = 1000;
        refresh.Tick += delegate { Start(null); };
    }

    public void Open()
    {
        if (!Visible)
        {
            EndEdit(); // drop edits abandoned when the window was closed
            startup.Checked = Installation.StartsWithWindows(); // may have changed in Task Manager
            if (updateButton.Enabled)
                updateMessage.Text = UpdateHint;
            Start(null);
            ShowRazer(null);
        }
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    public void ShowUpdated(string text)
    {
        tray.ShowBalloonTip(5000, "Updated to version " + Application.ProductVersion, text, ToolTipIcon.Info);
    }

    // Installs the newest release, if there is one, and restarts.
    async void UpdateApp()
    {
        updateButton.Enabled = false;
        updateMessage.Text = "Checking...";
        string result;
        try
        {
            Release latest = await Task.Run(new Func<Release>(Updater.Latest));
            if (!Updater.IsNewer(latest))
                result = "You have the latest version.";
            else
            {
                updateMessage.Text = "Downloading version " + latest.Version + "...";
                byte[] file = await Task.Run(() => Updater.Download(latest));
                if (razerBusy)
                    result = "Finish changing Razer's software first, then try again.";
                else
                {
                    await mouseGate.WaitAsync(); // let a change to the mouse finish
                    if (await Task.Run(() => Installation.ReplaceSelf(file)))
                    {
                        RestartRequested = true;
                        RestartHidden = !Visible;
                        Application.Exit();
                        return;
                    }
                    mouseGate.Release();
                    result = "Could not replace the app's file. Its folder may be write-protected.";
                }
            }
        }
        catch (Exception e)
        {
            result = e.Message;
        }
        updateMessage.Text = result;
        updateButton.Enabled = true;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, 4); // dark title bar
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // An uninstaller may have finished in the meantime.
        if (!razerBusy && uninstallButton.Enabled != RazerSoftware.Installed().Any())
            ShowRazer(null);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        refresh.Enabled = Visible;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        Application.ExitThread(); // closed by something other than the X button
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
            tray.Dispose();
        }
        base.Dispose(disposing);
    }

    void ClickDpi(int index)
    {
        if (shown == null)
            return;
        if (shown.StagesX == null)
            Start(m => m.SetDpi(Presets[index], Presets[index]));
        else if (index < shown.StagesX.Length)
            Start(m => m.SelectStage(index + 1));
        else
            BeginEdit(shown.StagesX.Length); // first empty box
    }

    void BeginEdit(int focus)
    {
        if (shown == null)
            return;
        int[] x = shown.StagesX ?? new[] { shown.DpiX }, y = shown.StagesY ?? new[] { shown.DpiY };
        for (int i = 0; i < dpiBoxes.Length; i++)
            dpiBoxes[i].Input.Text = i < x.Length ? DpiText(x[i], y[i]) : "";
        SetEditing(true);
        dpiBoxes[focus].Input.Focus();
    }

    void EndEdit()
    {
        bool focus = editing;
        SetEditing(false);
        if (focus)
            edit.Focus();
    }

    void SetEditing(bool on)
    {
        editing = on;
        int boxes = shown != null && shown.StagesX == null ? 1 : dpiBoxes.Length;
        for (int i = 0; i < dpiBoxes.Length; i++)
        {
            dpiBoxes[i].Visible = on && i < boxes;
            dpiButtons[i].Visible = !on;
        }
        save.Visible = cancel.Visible = on;
        edit.Visible = !on;
        AcceptButton = on ? save : null;
        CancelButton = on ? cancel : null;
        ShowMessage(null);
    }

    async void SaveDpi()
    {
        if (saving || shown == null)
            return;
        List<int> xs = new List<int>(), ys = new List<int>();
        int active = 1;
        for (int i = 0; i < dpiBoxes.Length; i++)
        {
            TextBox box = dpiBoxes[i].Input;
            if (!dpiBoxes[i].Visible || box.Text.Trim() == "")
                continue;
            int x, y;
            if (!ParseDpi(box.Text, out x, out y))
            {
                ShowMessage("DPI must be " + Mouse.MinDpi + " to " + Mouse.MaxDpi + ", or two values like 800x1600");
                box.Focus();
                return;
            }
            xs.Add(x);
            ys.Add(y);
            if (i == ActiveDpi(shown))
                active = xs.Count; // stay on the same stage
        }
        if (xs.Count == 0)
        {
            ShowMessage("Enter at least one DPI");
            dpiBoxes[0].Input.Focus();
            return;
        }

        bool stages = shown.StagesX != null;
        saving = true;
        save.Enabled = false;
        bool saved = await Run(m =>
        {
            if (stages)
                m.SetStages(xs.ToArray(), ys.ToArray(), active);
            else
                m.SetDpi(xs[0], ys[0]);
        });
        saving = false;
        save.Enabled = shown != null;
        if (saved && editing)
            EndEdit();
    }

    async void Start(Action<Mouse> change)
    {
        await Run(change);
    }

    // Applies a change, if any, then shows what the mouse reports. Returns whether all of it worked.
    async Task<bool> Run(Action<Mouse> change)
    {
        if (change == null && mouseGate.CurrentCount == 0)
            return true; // a periodic refresh can skip a turn

        MouseState state = null;
        string error = null;
        await mouseGate.WaitAsync();
        await Task.Run(delegate
        {
            try
            {
                using (Mouse mouse = Mouse.Open())
                {
                    if (change != null)
                    {
                        try { change(mouse); }
                        catch (Exception e) { error = e.Message; }
                    }
                    state = mouse.Read();
                }
            }
            catch (Exception e)
            {
                error = error ?? e.Message;
            }
        });
        mouseGate.Release();

        bool reconnected = state != null && shown == null;
        ShowState(state);
        if (error != null || change != null || reconnected)
            ShowMessage(error);
        return error == null;
    }

    // Index of the DPI button matching the mouse's current DPI, or -1.
    static int ActiveDpi(MouseState state)
    {
        if (state.StagesX == null)
            return state.DpiX == state.DpiY ? Array.IndexOf(Presets, state.DpiX) : -1;
        // Several stages can have the same DPI, so try the one the mouse reports first.
        int reported = state.ActiveStage - 1;
        if (reported >= 0 && reported < state.StagesX.Length && IsStage(state, reported))
            return reported;
        for (int i = 0; i < state.StagesX.Length; i++)
            if (IsStage(state, i))
                return i;
        return -1;
    }

    static bool IsStage(MouseState state, int i)
    {
        return state.StagesX[i] == state.DpiX && state.StagesY[i] == state.DpiY;
    }

    static string DpiText(int x, int y)
    {
        return x == y ? x.ToString() : x + "x" + y;
    }

    // Reads what DpiText writes. Returns false if it is malformed or out of range.
    static bool ParseDpi(string text, out int x, out int y)
    {
        string[] parts = text.Trim().ToLowerInvariant().Split('x');
        y = 0;
        if (!int.TryParse(parts[0], out x) || parts.Length > 2 || !int.TryParse(parts[parts.Length - 1], out y))
            return false;
        return x >= Mouse.MinDpi && x <= Mouse.MaxDpi && y >= Mouse.MinDpi && y <= Mouse.MaxDpi;
    }

    void ShowState(MouseState state)
    {
        shown = state;
        bool connected = state != null;
        title.Text = connected ? state.Name : "Razer mouse";
        status.Text = connected ? "\u25CF Connected" : "\u25CF Not connected";
        status.ForeColor = connected ? Theme.Accent : Theme.Error;
        dpiCard.Text = connected ? DpiText(state.DpiX, state.DpiY) : "\u2013";
        rateCard.Text = connected && state.PollRate > 0 ? state.PollRate + " Hz" : "\u2013";

        edit.Enabled = connected;
        save.Enabled = connected && !saving;
        int activeDpi = connected ? ActiveDpi(state) : -1;
        for (int i = 0; i < dpiButtons.Length; i++)
        {
            FlatButton button = dpiButtons[i];
            button.Enabled = connected;
            button.Active = i == activeDpi;
            if (!connected)
                continue;
            bool empty = state.StagesX != null && i >= state.StagesX.Length;
            button.Text = empty ? "+" : state.StagesX == null ? Presets[i].ToString()
                : DpiText(state.StagesX[i], state.StagesY[i]);
            button.AccessibleName = empty ? "Add a DPI value" : button.Text + " DPI";
        }

        int rates = 0;
        for (int i = 0; i < rateButtons.Length; i++)
        {
            bool offered = !connected || state.Rates.Contains(Rates[i]);
            rateButtons[i].Enabled = connected;
            rateButtons[i].Visible = offered;
            rateButtons[i].Active = connected && Rates[i] == state.PollRate;
            if (offered)
                rates++;
        }
        // Supported rates are always the first ones, so hidden buttons leave no gaps.
        Arrange(rateButtons, rates);
    }

    // Spreads a row of controls over the content width in equal columns.
    void Arrange(Control[] row, int columns)
    {
        int gap = divider.Width * 8 / 380;
        for (int i = 0; i < columns; i++)
        {
            int left = divider.Left + i * (divider.Width + gap) / columns;
            int right = divider.Left + (i + 1) * (divider.Width + gap) / columns - gap;
            row[i].SetBounds(left, 0, right - left, 0, BoundsSpecified.X | BoundsSpecified.Width);
        }
    }

    // Shows whether Razer's software is on, with the result of a change if there was one.
    async void ShowRazer(string result)
    {
        bool on = false, canRestore = false, installed = false;
        string error = null;
        await Task.Run(delegate
        {
            try
            {
                on = RazerSoftware.IsOn();
                canRestore = RazerSoftware.CanRestore();
                installed = RazerSoftware.Installed().Any();
            }
            catch (Exception e) { error = e.Message; }
        });
        if (razerBusy)
            return; // a change started meanwhile and will show its own result
        bool gone = !on && !canRestore && !installed;
        razerOn = on && !(restoreFailed && canRestore);
        razerStatus.Text = error != null ? "Unknown" : gone ? "Not installed" : on ? "On" : "Off";
        uninstallButton.Enabled = installed;
        razerButton.Text = razerOn || !canRestore ? "Turn off" : "Turn back on";
        razerButton.Enabled = on || canRestore;
        razerMessage.Text = error ?? result ?? (on
            ? "Turn off stops it and keeps it from starting, without uninstalling."
            : gone ? "" : "Not running and won't start with Windows.");
    }

    async void UninstallRazer()
    {
        List<RazerProgram> programs = RazerSoftware.Installed();
        if (programs.Count == 0)
        {
            ShowRazer(null);
            return;
        }
        string names = string.Join("\n", programs.Select(p => "  \u2022 " + p.Name));
        if (MessageBox.Show(this, "This will uninstall:\n\n" + names
            + "\n\nLighting effects, macros and profiles made in Razer's software will stop working on all your Razer devices."
            + " This can't be undone from here; you would have to install it again.\n\n"
            + "Razer's own uninstaller will open. If it shows a list of apps, open its menu and choose \"Uninstall All\".\n\nContinue?",
            "Uninstall Razer software", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        razerBusy = true;
        razerButton.Enabled = uninstallButton.Enabled = false;
        razerMessage.Text = "Waiting for Razer's uninstaller...";
        string result = null;
        for (int i = 0; i < programs.Count; i++)
        {
            RazerProgram program = programs[i];
            if (!program.IsInstalled())
                continue; // removed along with an earlier one
            bool started = true;
            string error = null;
            await Task.Run(delegate
            {
                try { started = RazerSoftware.Uninstall(program); }
                catch (Exception e) { error = e.Message; }
            });
            result = error ?? result;
            if (!started)
            {
                result = "Cancelled.";
                break;
            }
            // Some uninstallers carry on in another process, and two at once would clash.
            if (i + 1 < programs.Count && program.IsInstalled() && MessageBox.Show(this,
                program.Name + " is still installed. If its uninstaller is still open, finish that first.\n\nContinue with "
                + programs[i + 1].Name + "?", "Uninstall Razer software", MessageBoxButtons.OKCancel) != DialogResult.OK)
                break;
        }
        razerBusy = false;
        bool left = RazerSoftware.Installed().Any();
        uninstallButton.Enabled = left;
        ShowRazer(result ?? (left
            ? "Still installed. If Razer's uninstaller is open, finish it there."
            : "Uninstalled. Restart Windows to finish."));
    }

    async void SwitchRazer()
    {
        bool turnOn = !razerOn;
        razerBusy = true;
        razerButton.Enabled = uninstallButton.Enabled = false;
        razerMessage.Text = "Working...";
        string result = null;
        await Task.Run(delegate
        {
            try
            {
                if (!RazerSoftware.Switch(turnOn))
                {
                    result = "Cancelled. Nothing was changed.";
                    return;
                }
                restoreFailed = false;
                if (turnOn)
                    result = "Restored. Open Synapse or restart Windows to use it.";
            }
            catch (Exception e)
            {
                restoreFailed = turnOn;
                result = e.Message;
            }
        });
        razerBusy = false;
        uninstallButton.Enabled = RazerSoftware.Installed().Any();
        ShowRazer(result);
    }

    // Shows an error below the DPI row, or a hint if there is none.
    void ShowMessage(string error)
    {
        bool stages = shown == null || shown.StagesX != null;
        message.Text = error ?? (editing
            ? "Enter " + Mouse.MinDpi + " to " + Mouse.MaxDpi + ", or 800x1600 for separate X and Y."
                + (stages ? " Leave a box empty to remove it." : "")
            : stages ? "Click to switch. The mouse's DPI button cycles through these."
            : "Click to switch, or Edit to set another value.");
        message.ForeColor = error != null ? Theme.Error : Theme.Muted;
    }

    StatCard AddCard(string caption, int x)
    {
        StatCard card = new StatCard(caption);
        card.SetBounds(x, 58, 184, 76);
        Controls.Add(card);
        return card;
    }

    Label AddLabel(string text, int x, int y, int width, int height, Color color)
    {
        Label label = new Label();
        label.Text = text;
        label.SetBounds(x, y, width, height);
        label.ForeColor = color;
        label.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(label);
        return label;
    }

    FlatButton AddButton(string text, int x, int y, int width, int height)
    {
        FlatButton button = new FlatButton();
        button.Text = text;
        button.SetBounds(x, y, width, height);
        Controls.Add(button);
        return button;
    }

    static Icon LoadIcon(Size size)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("rzmouse.ico"))
            return new Icon(stream, size);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
