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
using Microsoft.Win32;

static class TrayProgram
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains(RazerSoftware.OffArgument))
            return RazerSoftware.SwitchMachine(false);
        if (args.Contains(RazerSoftware.OnArgument))
            return RazerSoftware.SwitchMachine(true);

        bool first;
        using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\rzmouse-show", out first))
        {
            if (!first)
            {
                AllowSetForegroundWindow(-1);
                show.Set();
                return 0;
            }

            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (MainForm form = new MainForm())
            {
                IntPtr handle = form.Handle; // BeginInvoke needs a handle even while hidden
                ThreadPool.RegisterWaitForSingleObject(show,
                    delegate { form.BeginInvoke(new Action(form.Open)); }, null, -1, false);
                if (!args.Contains("--tray"))
                    form.Open();
                Application.Run();
            }
        }
        return 0;
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();
}

static class Theme
{
    public static readonly Color Back = Color.FromArgb(24, 26, 31);
    public static readonly Color Surface = Color.FromArgb(39, 42, 50);
    public static readonly Color Hover = Color.FromArgb(54, 58, 69);
    public static readonly Color Text = Color.FromArgb(232, 234, 238);
    public static readonly Color Muted = Color.FromArgb(150, 156, 168);
    public static readonly Color Accent = Color.FromArgb(77, 163, 255);
    public static readonly Color Error = Color.FromArgb(255, 107, 107);
}

sealed class MenuColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
    public override Color MenuBorder { get { return Theme.Hover; } }
    public override Color MenuItemBorder { get { return Theme.Hover; } }
    public override Color MenuItemSelected { get { return Theme.Hover; } }
}

sealed class MainForm : Form
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "rzmouse";
    static readonly string RunCommand = "\"" + Application.ExecutablePath + "\" --tray";

    static readonly int[] Rates = { 125, 500, 1000, 2000, 4000, 8000 };

    readonly Label title, status, dpiLabel, current, hint, message, razerStatus, razerMessage;
    readonly TextBox[] stageBoxes = new TextBox[Mouse.MaxStages];
    readonly Button[] rateButtons = new Button[Rates.Length];
    readonly Button apply, razerButton, uninstallButton;
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer();
    readonly SemaphoreSlim mouseGate = new SemaphoreSlim(1); // one exchange with the mouse at a time
    int[] loadedStages; // stages last copied into the boxes; null while disconnected
    bool hasStages = true;
    bool razerOn;
    bool razerBusy; // switching or uninstalling Razer's software

    public MainForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(400, 446);
        Text = "Mouse settings";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = LoadIcon(SystemInformation.IconSize);

        title = AddLabel("Razer mouse", 18, 14, 262, 30, Theme.Text);
        title.Font = new Font("Segoe UI Semibold", 13f);
        title.AutoEllipsis = true;
        status = AddLabel("", 280, 14, 100, 30, Theme.Muted);
        status.TextAlign = ContentAlignment.MiddleRight;

        dpiLabel = AddLabel("DPI stages", 18, 62, 150, 22, Theme.Text);
        current = AddLabel("", 180, 62, 200, 22, Theme.Muted);
        current.TextAlign = ContentAlignment.MiddleRight;
        for (int i = 0; i < stageBoxes.Length; i++)
        {
            TextBox box = new TextBox();
            box.SetBounds(20 + i * 74, 88, 64, 25);
            box.AccessibleName = "DPI stage " + (i + 1);
            box.MaxLength = 5;
            box.TextAlign = HorizontalAlignment.Center;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.BackColor = Theme.Surface;
            box.ForeColor = Theme.Text;
            box.KeyPress += delegate(object s, KeyPressEventArgs e)
            {
                e.Handled = !char.IsControl(e.KeyChar) && (e.KeyChar < '0' || e.KeyChar > '9');
            };
            stageBoxes[i] = box;
            Controls.Add(box);
        }
        hint = AddLabel("The mouse's DPI button cycles through these.", 18, 118, 364, 20, Theme.Muted);
        message = AddLabel("", 18, 144, 270, 40, Theme.Muted);
        apply = AddButton("Apply", 300, 148, 80, 30);
        apply.Click += delegate { ApplyStages(); };
        AcceptButton = apply;

        AddLabel("Polling rate (Hz)", 18, 194, 200, 22, Theme.Text);
        for (int i = 0; i < rateButtons.Length; i++)
        {
            int hz = Rates[i];
            rateButtons[i] = AddButton(hz.ToString(), 20 + i * 61, 220, 55, 30);
            rateButtons[i].Click += delegate { Run(m => m.SetPoll(hz), "Polling rate set to " + hz + " Hz"); };
        }

        CheckBox startup = new CheckBox();
        startup.Text = "Start with Windows";
        startup.SetBounds(20, 270, 200, 26);
        startup.FlatStyle = FlatStyle.Flat;
        startup.Checked = StartsWithWindows();
        startup.CheckedChanged += delegate { SetStartsWithWindows(startup.Checked); };
        Controls.Add(startup);

        AddLabel("", 20, 308, 360, 1, Theme.Text).BackColor = Theme.Hover;
        AddLabel("Razer's own software", 18, 320, 200, 22, Theme.Text);
        razerStatus = AddLabel("", 220, 320, 160, 22, Theme.Muted);
        razerStatus.TextAlign = ContentAlignment.MiddleRight;
        razerMessage = AddLabel("", 18, 346, 250, 42, Theme.Muted);
        razerButton = AddButton("Turn off", 280, 352, 100, 30);
        razerButton.Enabled = false;
        razerButton.Click += delegate { SwitchRazer(); };
        AddLabel("Or remove it from this PC for good.", 18, 396, 250, 30, Theme.Muted);
        uninstallButton = AddButton("Uninstall...", 280, 396, 100, 30);
        uninstallButton.Enabled = false;
        uninstallButton.Click += delegate { UninstallRazer(); };
        ResumeLayout(false);
        PerformAutoScale();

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
        refresh.Tick += delegate { Run(null, null); };
    }

    public void Open()
    {
        if (!Visible)
        {
            message.Text = "";
            loadedStages = null; // drop edits abandoned when the window was closed
            Run(null, null);
            ShowRazer(null);
        }
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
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

    void ApplyStages()
    {
        List<int> stages = new List<int>();
        foreach (TextBox box in stageBoxes)
        {
            if (box.Text.Trim() == "")
                continue;
            int dpi;
            if (!int.TryParse(box.Text, out dpi) || dpi < Mouse.MinDpi || dpi > Mouse.MaxDpi)
            {
                ShowMessage("DPI must be " + Mouse.MinDpi + " to " + Mouse.MaxDpi, true);
                box.Focus();
                return;
            }
            stages.Add(dpi);
        }
        if (stages.Count == 0)
        {
            ShowMessage("Enter at least one DPI", true);
            return;
        }
        if (hasStages)
            Run(m => m.SetStages(stages.ToArray()), "DPI applied");
        else
            Run(m => m.SetDpi(stages[0], stages[0]), "DPI applied");
    }

    // Applies a change, if any, then shows what the mouse reports.
    async void Run(Action<Mouse> change, string done)
    {
        if (change == null && mouseGate.CurrentCount == 0)
            return; // a periodic refresh can skip a turn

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

        bool reconnected = state != null && loadedStages == null;
        ShowState(state);
        if (state == null)
            ShowMessage(error, true);
        else if (change != null)
            ShowMessage(error ?? done, error != null);
        else if (reconnected)
            ShowMessage("", false);
    }

    void ShowState(MouseState state)
    {
        bool connected = state != null;
        title.Text = connected ? state.Name : "Razer mouse";
        status.Text = connected ? "Connected" : "Not connected";
        status.ForeColor = connected ? Theme.Accent : Theme.Error;
        current.Text = !connected ? ""
            : "Current: " + state.DpiX + (state.DpiX == state.DpiY ? "" : " x " + state.DpiY);

        // Refill only when the mouse's stages changed, so polling never overwrites typing.
        int[] stages = connected ? state.StagesX ?? new[] { state.DpiX } : null;
        if (connected && (loadedStages == null || !stages.SequenceEqual(loadedStages)))
            for (int i = 0; i < stageBoxes.Length; i++)
                stageBoxes[i].Text = i < stages.Length ? stages[i].ToString() : "";
        loadedStages = stages;

        if (connected)
        {
            hasStages = state.StagesX != null;
            dpiLabel.Text = hasStages ? "DPI stages" : "DPI";
            hint.Visible = hasStages;
            for (int i = 1; i < stageBoxes.Length; i++)
                stageBoxes[i].Visible = hasStages;
        }

        apply.Enabled = connected;
        for (int i = 0; i < rateButtons.Length; i++)
        {
            bool active = connected && Rates[i] == state.PollRate;
            rateButtons[i].Enabled = connected;
            rateButtons[i].Visible = !connected || state.Rates.Contains(Rates[i]);
            rateButtons[i].BackColor = active ? Theme.Accent : Theme.Surface;
            rateButtons[i].ForeColor = active ? Theme.Back : Theme.Text;
            rateButtons[i].FlatAppearance.MouseOverBackColor = active ? Theme.Accent : Theme.Hover;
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
        razerOn = on;
        razerStatus.Text = error != null ? "Unknown" : gone ? "Not installed" : on ? "On" : "Off";
        uninstallButton.Enabled = installed;
        razerButton.Text = on || !canRestore ? "Turn off" : "Turn back on";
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
                    result = "Cancelled. Nothing was changed.";
                else if (turnOn)
                    result = "Restored. Open Synapse or restart Windows to use it.";
            }
            catch (Exception e) { result = e.Message; }
        });
        razerBusy = false;
        uninstallButton.Enabled = RazerSoftware.Installed().Any();
        ShowRazer(result);
    }

    void ShowMessage(string text, bool error)
    {
        message.Text = text;
        message.ForeColor = error ? Theme.Error : Theme.Muted;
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

    Button AddButton(string text, int x, int y, int width, int height)
    {
        Button button = new Button();
        button.Text = text;
        button.SetBounds(x, y, width, height);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Theme.Hover;
        button.BackColor = Theme.Surface;
        Controls.Add(button);
        return button;
    }

    static Icon LoadIcon(Size size)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("rzmouse.ico"))
            return new Icon(stream, size);
    }

    static bool StartsWithWindows()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
            return key != null && RunCommand.Equals(key.GetValue(RunName) as string, StringComparison.OrdinalIgnoreCase);
    }

    static void SetStartsWithWindows(bool enabled)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (enabled)
                key.SetValue(RunName, RunCommand);
            else
                key.DeleteValue(RunName, false);
        }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
