#region header

// MouseJiggler - MainForm.cs
// 
// Created by: Alistair J R Young (avatar) at 2021/01/24 1:57 AM.
// Updates by: Dimitris Panokostas (midwan)

#endregion

#region using

using ArkaneSystems.MouseJiggler.Properties;
using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Threading;
using System.Windows.Forms;
using Windows.Win32.UI.Input.KeyboardAndMouse;

#endregion

namespace ArkaneSystems.MouseJiggler;

public partial class MainForm : Form
{
  private const int MaxNotifyIconTextLength = 63;
  private const int ToggleJigglingHotKeyId = 1;
  private const int HotKeyMessage = 0x0312;
  private const int PowerBroadcastMessage = 0x0218; // WM_POWERBROADCAST
  private const int ResumeSuspendEvent = 0x0007; // PBT_APMRESUMESUSPEND
  private const int ResumeAutomaticEvent = 0x0012; // PBT_APMRESUMEAUTOMATIC
  private const HOT_KEY_MODIFIERS ToggleJigglingHotKeyModifiers = HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_SHIFT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
  private const VIRTUAL_KEY ToggleJigglingHotKeyKey = VIRTUAL_KEY.VK_J;
  private const string ToggleJigglingHotKeyText = "Ctrl+Shift+J";

  private bool _hotKeyRegistered;

  /// <summary>
  ///     Constructor for use by the form designer.
  /// </summary>
  public MainForm ()
      : this (false, false, JiggleMode.Normal, false, 1, 1, false, false)
  { }

  public MainForm (bool jiggleOnStartup, bool minimizeOnStartup, JiggleMode jiggleMode, bool randomTimer, int jigglePeriod, int jiggleDistance, bool showSettings, bool respectLockedState)
  {
    this.InitializeComponent ();

    // Sempre Online icon for the window (title bar / taskbar) and the notification area.
    // Colored while active, gray while turned off (see UpdateStateIcons).
    this._windowIconOn = AppIcon.Get (new System.Drawing.Size (32, 32));
    this._windowIconOff = AppIcon.GetGray (new System.Drawing.Size (32, 32));
    this._trayIconOn = AppIcon.Get (SystemInformation.SmallIconSize);
    this._trayIconOff = AppIcon.GetGray (SystemInformation.SmallIconSize);
    this.Icon = this._windowIconOff;
    this.niTray.Icon = this._trayIconOff;

    this.cmbJiggleMode.Format += (_, e) =>
    {
      if (e.ListItem is JiggleMode mode)
        e.Value = GetJiggleModeDisplayName (mode);
    };

    // Initialize JiggleMode combo box with enum values
    this.cmbJiggleMode.Items.Clear ();
    foreach (JiggleMode mode in Enum.GetValues<JiggleMode> ())
    {
      _ = this.cmbJiggleMode.Items.Add (mode);
    }

    // Jiggling on startup?
    this.JiggleOnStartup = jiggleOnStartup;

    // Set settings properties
    // We do this by setting the controls, and letting them set the properties.

    this.cbMinimize.Checked = minimizeOnStartup;
    this.cmbJiggleMode.SelectedItem = jiggleMode;
    this.cbRandom.Checked = randomTimer;
    this.cbRespectLockedState.Checked = respectLockedState;

    // Validate jigglePeriod before setting it
    if (jigglePeriod >= this.nudPeriod.Minimum && jigglePeriod <= this.nudPeriod.Maximum)
      this.nudPeriod.Value = jigglePeriod;
    else
      // Handle invalid jigglePeriod value, e.g., set to default or raise an error
      this.nudPeriod.Value = this.nudPeriod.Minimum; // or any default value within the range
    this.JigglePeriod = (int)this.nudPeriod.Value;

    // Validate jiggleDistance before setting it
    if (jiggleDistance >= this.nudDistance.Minimum && jiggleDistance <= this.nudDistance.Maximum)
      this.nudDistance.Value = jiggleDistance;
    else
      // Handle invalid jiggleDistance value, e.g., set to default or raise an error
      this.nudDistance.Value = this.nudDistance.Minimum; // or any default value within the range
    this.JiggleDistance = (int)this.nudDistance.Value;

    // The settings panel is always shown (the "Settings..." toggle was removed),
    // so the showSettings option no longer changes anything.
    _ = showSettings;

    // Mouse or keyboard (F15) mode, remembered between runs.
    var keyboardMode = string.Equals (Settings.Default.InputMode, "Keyboard", StringComparison.OrdinalIgnoreCase);
    this.rbKeyboard.Checked = keyboardMode;
    this.rbMouse.Checked = !keyboardMode;
    this.ApplyInputModeLayout ();

    // First run: "Start with Windows" is on by default. After that, the user's choice (the Run entry) rules.
    if (!Settings.Default.FirstRunDone)
    {
      WriteStartWithWindowsEntry ();
      Settings.Default.FirstRunDone = true;
      Settings.Default.Save ();
    }

    // "Start with Windows" reflects the real state of the Run registry entry.
    this._initializing = true;
    this.cbStartWithWindows.Checked = IsStartWithWindowsEnabled ();
    this._initializing = false;

    // Portable: if the exe was moved (e.g. to C:\), make the startup entry follow it.
    if (this.cbStartWithWindows.Checked)
      WriteStartWithWindowsEntry ();

    // Component initial setting
    this.tsmiStartJiggling.Visible = !this.cbJiggling.Checked;
    this.tsmiStopJiggling.Visible = this.cbJiggling.Checked;
  }

  public bool JiggleOnStartup { get; }

  private void MainForm_Load (object sender, EventArgs e)
  {
    this.ApplyPalette ();

    // The notification-area icon is always there, with the window open or hidden.
    this.niTray.Visible = true;
    this.UpdateNotificationAreaText ();

    SystemEvents.SessionSwitch += this.SystemEvents_SessionSwitch;

    // Listen for an external "--stop-jiggling" invocation asking us to stop, so that can be driven
    // from Task Scheduler (or similar) without building a timer into the app itself.
    this._stopJigglingEvent = new EventWaitHandle (false, EventResetMode.AutoReset, Helpers.StopJigglingEventName);
    this._stopJigglingWait = ThreadPool.RegisterWaitForSingleObject (this._stopJigglingEvent, this.OnStopJigglingRequested, null, Timeout.Infinite, false);

    if (this.JiggleOnStartup)
      this.cbJiggling.Checked = true;
  }

  protected override void OnFormClosing (FormClosingEventArgs e)
  {
    // Closing the window (X button, Alt+F4) only hides it to the notification area.
    // The application really exits through the tray menu's Exit item (Application.Exit),
    // or when Windows shuts down / the user logs off.
    if (e.CloseReason == CloseReason.UserClosing)
    {
      e.Cancel = true;
      this.MinimizeToTray ();
      return;
    }

    SystemEvents.SessionSwitch -= this.SystemEvents_SessionSwitch;

    this._stopJigglingWait?.Unregister (null);
    this._stopJigglingEvent?.Dispose ();

    base.OnFormClosing (e);
  }

  private EventWaitHandle? _stopJigglingEvent;

  private RegisteredWaitHandle? _stopJigglingWait;

  private void OnStopJigglingRequested (object? state, bool timedOut)
  {
    if (this.IsDisposed)
      return;

    if (this.InvokeRequired)
    {
      this.BeginInvoke (new WaitOrTimerCallback (this.OnStopJigglingRequested), state, timedOut);
      return;
    }

    this.cbJiggling.Checked = false;
  }

  private readonly System.Drawing.Icon _windowIconOn;
  private readonly System.Drawing.Icon _windowIconOff;
  private readonly System.Drawing.Icon _trayIconOn;
  private readonly System.Drawing.Icon _trayIconOff;

  /// <summary>Colored icons while active, gray while turned off.</summary>
  private void UpdateStateIcons ()
  {
    var on = this.cbJiggling.Checked;
    var tray = on ? this._trayIconOn : this._trayIconOff;
    var window = on ? this._windowIconOn : this._windowIconOff;
    if (this.niTray.Icon != tray)
      this.niTray.Icon = tray;
    if (this.Icon != window)
      this.Icon = window;
  }

  private void UpdateNotificationAreaText ()
  {
    this.UpdateStateIcons ();
    if (!this.cbJiggling.Checked)
    {
      this.niTray.Text = GetResourceString ("MainForm_TrayNotJiggling");
    }
    else if (this.KeyboardMode)
    {
      var text = string.Format (GetResourceString ("MainForm_TrayKeyboardStatusFormat"), this.JigglePeriod);
      var ellipsis = GetResourceString ("MainForm_TrayEllipsis");
      this.niTray.Text = text.Length > MaxNotifyIconTextLength ? text[..(MaxNotifyIconTextLength - ellipsis.Length)] + ellipsis : text;
    }
    else
    {
      var randomSegment = this.RandomTimer ? GetResourceString ("MainForm_TrayRandomSegment") : string.Empty;
      var mode = GetJiggleModeDisplayName (this.JiggleMode);
      var text = string.Format (GetResourceString ("MainForm_TrayStatusFormat"), this.JigglePeriod, randomSegment, mode, this.JiggleDistance);
      var ellipsis = GetResourceString ("MainForm_TrayEllipsis");
      this.niTray.Text = text.Length > MaxNotifyIconTextLength ? text[..(MaxNotifyIconTextLength - ellipsis.Length)] + ellipsis : text;
    }
  }

  private static string GetJiggleModeDisplayName (JiggleMode mode) => mode switch
  {
    JiggleMode.Normal => GetResourceString ("JiggleMode_Normal_DisplayName"),
    JiggleMode.Zen => GetResourceString ("JiggleMode_Zen_DisplayName"),
    JiggleMode.Circle => GetResourceString ("JiggleMode_Circle_DisplayName"),
    JiggleMode.Linear => GetResourceString ("JiggleMode_Linear_DisplayName"),
    _ => mode.ToString ()
  };

  private static string GetResourceString (string key) => Resources.ResourceManager.GetString (key, Resources.Culture) ?? key;

  private void cmdAbout_Click (object sender, EventArgs e) => new AboutBox ().ShowDialog (this);

  private void trayMenu_ClickOpen (object sender, EventArgs e) => this.niTray_DoubleClick (sender, e);

  private void trayMenu_ClickExit (object sender, EventArgs e) => Application.Exit ();

  private void trayMenu_ClickStartJiggling (object sender, EventArgs e)
  {
    this.cbJiggling.Checked = true;
    this.UpdateNotificationAreaText ();
  }

  private void trayMenu_ClickStopJiggling (object sender, EventArgs e)
  {
    this.cbJiggling.Checked = false;
    this.UpdateNotificationAreaText ();
  }

  protected override void OnHandleCreated (EventArgs e)
  {
    base.OnHandleCreated (e);
    Theme.ApplyTitleBar (this);
    this.RegisterToggleJigglingHotKey ();
  }

  /// <summary>
  ///     Sempre Online palette: light surface, purple top bar (with "Ativado") across the whole width,
  ///     teal "?" button. Sizes use the same design-unit scaling as <see cref="ApplyInputModeLayout" />.
  /// </summary>
  protected override void OnPaintBackground (PaintEventArgs e) => Theme.PaintFormBackground (this, e.Graphics);

  private void ApplyPalette ()
  {
    var f = this.panelSettings.Width / 309f;
    int S (int v) => (int)Math.Round (v * f);

    this.BackColor = Theme.Surface;
    this.ForeColor = Theme.OnSurface;

    // Gradient background (painted by the form) shows through the layout panels, labels and toggles.
    this.DoubleBuffered = true;
    Theme.MakeTransparent (this.flpLayout, this.panelSettings, this.lblPeriodLabel, this.lblDistanceLabel,
        this.rbMouse, this.rbKeyboard, this.cbRandom, this.cbRespectLockedState, this.cbMinimize, this.cbStartWithWindows);

    // Top bar spans the full window width, flush with the title bar.
    this.flpLayout.Padding = Padding.Empty;
    this.flpLayout.Margin = Padding.Empty;
    this.panelBase.Margin = Padding.Empty;
    this.panelSettings.Margin = new Padding (S (8), S (8), S (8), S (8));
    this.panelBase.Size = new System.Drawing.Size (this.panelSettings.Width + S (16), S (44));
    this.panelBase.BackColor = Theme.Primary;

    this.cbJiggling.ForeColor = Theme.OnPrimary;
    this.cbJiggling.Font = new System.Drawing.Font (this.Font, System.Drawing.FontStyle.Bold);
    this.cbJiggling.Location = new System.Drawing.Point (S (18), (this.panelBase.Height - this.cbJiggling.Height) / 2);

    // Check boxes / radio buttons in teal (like the OK / "?" buttons), with a black tick.
    Theme.StyleToggle (this.cbJiggling, Theme.Secondary, Theme.OnSecondary, Theme.OnPrimary, Theme.Primary);
    foreach (var t in new ButtonBase[] { this.cbRandom, this.cbRespectLockedState, this.cbMinimize, this.cbStartWithWindows })
      Theme.StyleToggle (t, Theme.Secondary, Theme.OnSecondary, Theme.UncheckedBorder, System.Drawing.Color.White);

    // Mouse / Teclado selector: a slightly darker teal.
    foreach (var t in new ButtonBase[] { this.rbMouse, this.rbKeyboard })
      Theme.StyleToggle (t, Theme.SecondaryDark, Theme.OnSecondary, Theme.UncheckedBorder, System.Drawing.Color.White);

    Theme.StyleAccentButton (this.cmdAbout);
    this.cmdAbout.Size = new System.Drawing.Size (S (32), S (32));
    this.cmdAbout.Location = new System.Drawing.Point (this.panelBase.Width - this.cmdAbout.Width - S (12), (this.panelBase.Height - this.cmdAbout.Height) / 2);
    this.cmdAbout.Font = new System.Drawing.Font (this.Font, System.Drawing.FontStyle.Bold);

    // Stretch the bar to the window's real inner width (no white strip on the right).
    this.PerformLayout ();
    if (this.ClientSize.Width > this.panelBase.Width)
    {
      this.panelBase.Width = this.ClientSize.Width;
      this.cmdAbout.Left = this.panelBase.Width - this.cmdAbout.Width - S (12);
    }
  }

  protected override void OnHandleDestroyed (EventArgs e)
  {
    this.UnregisterToggleJigglingHotKey ();
    base.OnHandleDestroyed (e);
  }

  protected override void WndProc (ref Message m)
  {
    if (m.Msg == HotKeyMessage && m.WParam == (IntPtr)ToggleJigglingHotKeyId)
      this.cbJiggling.Checked = !this.cbJiggling.Checked;
    else if (m.Msg == PowerBroadcastMessage
        && (m.WParam == (IntPtr)ResumeSuspendEvent || m.WParam == (IntPtr)ResumeAutomaticEvent))
      this.RestartJiggleTimerIfActive ();

    base.WndProc (ref m);
  }

  private void RegisterToggleJigglingHotKey ()
  {
    if (this._hotKeyRegistered)
      return;

    this._hotKeyRegistered = Helpers.RegisterHotKey (this.Handle,
        ToggleJigglingHotKeyId,
        ToggleJigglingHotKeyModifiers,
        ToggleJigglingHotKeyKey);

    if (!this._hotKeyRegistered)
    {
      _ = MessageBox.Show (this,
          string.Format (GetResourceString ("MainForm_HotKeyRegistrationFailed"), ToggleJigglingHotKeyText),
          @"Sempre Online",
          MessageBoxButtons.OK,
          MessageBoxIcon.Warning);
    }
  }

  private void UnregisterToggleJigglingHotKey ()
  {
    if (!this._hotKeyRegistered)
      return;

    Helpers.UnregisterHotKey (this.Handle, ToggleJigglingHotKeyId);
    this._hotKeyRegistered = false;
  }

  #region Property synchronization


  private void cbMinimize_CheckedChanged (object sender, EventArgs e) => this.MinimizeOnStartup = this.cbMinimize.Checked;

  private void cmbJiggleMode_SelectedIndexChanged (object sender, EventArgs e)
  {
    if (this.cmbJiggleMode.SelectedItem is JiggleMode mode)
    {
      this.JiggleMode = mode;
      this.Pattern = mode switch
      {
        JiggleMode.Normal => JigglePatterns.Normal,
        JiggleMode.Zen => JigglePatterns.Zen,
        JiggleMode.Circle => JigglePatterns.Circle,
        JiggleMode.Linear => JigglePatterns.Linear,
        _ => throw new ArgumentOutOfRangeException (null, mode, GetResourceString ("Error_NoPatternForMode"))
      };
    }
  }

  private void cbRandom_CheckedChanged (object sender, EventArgs e) => this.RandomTimer = this.cbRandom.Checked;

  private void cbRespectLockedState_CheckedChanged (object sender, EventArgs e) => this.RespectLockedState = this.cbRespectLockedState.Checked;

  private void nudPeriod_ValueChanged (object sender, EventArgs e) => this.JigglePeriod = (int)this.nudPeriod.Value;

  private void nudDistance_ValueChanged (object sender, EventArgs e) => this.JiggleDistance = (int)this.nudDistance.Value;

  #endregion Property synchronization

  #region Mouse / keyboard mode

  private bool _initializing;

  /// <summary>
  ///     True when the app presses F15 (like Caffeine) instead of moving the mouse.
  /// </summary>
  private bool KeyboardMode => this.rbKeyboard.Checked;

  private void rbInputMode_CheckedChanged (object? sender, EventArgs e)
  {
    // Both radio buttons raise this; only react to the one that became checked.
    if (sender is RadioButton { Checked: false })
      return;

    Settings.Default.InputMode = this.KeyboardMode ? "Keyboard" : "Mouse";
    Settings.Default.Save ();

    this.ApplyInputModeLayout ();
    this.Step = 0;
    this.UpdateNotificationAreaText ();
  }

  /// <summary>
  ///     Lays out the options for the current mode. Positions are given in design units (the panel is
  ///     309 wide at design time) and scaled by the panel's actual width, so they stay right at any DPI.
  ///     Mouse: pattern + random, interval, distance, then the general options.
  ///     Keyboard: only interval and random, then the general options.
  /// </summary>
  private void ApplyInputModeLayout ()
  {
    var f = this.panelSettings.Width / 309f;
    void Place (Control c, int x, int y) => c.Location = new System.Drawing.Point ((int)Math.Round (x * f), (int)Math.Round (y * f));

    var mouse = !this.KeyboardMode;

    this.panelSettings.SuspendLayout ();

    this.cmbJiggleMode.Visible = mouse;
    this.cbRandom.Visible = mouse;
    this.lblDistanceLabel.Visible = mouse;
    this.nudDistance.Visible = mouse;

    Place (this.rbMouse, 10, 7);
    Place (this.rbKeyboard, 100, 7);

    int row;
    if (mouse)
    {
      Place (this.cmbJiggleMode, 10, 36);
      Place (this.cbRandom, 158, 40);
      Place (this.lblPeriodLabel, 10, 69);
      Place (this.nudPeriod, 156, 65);
      Place (this.lblDistanceLabel, 10, 98);
      Place (this.nudDistance, 156, 94);
      row = 123;
    }
    else
    {
      Place (this.lblPeriodLabel, 10, 40);
      Place (this.nudPeriod, 156, 36);
      row = 65;
    }

    // General options, one per line, in this order.
    Place (this.cbStartWithWindows, 10, row);
    Place (this.cbMinimize, 10, row + 25);
    Place (this.cbRespectLockedState, 10, row + 50);

    this.panelSettings.Height = (int)Math.Round ((row + 74) * f);

    this.panelSettings.ResumeLayout ();
  }

  #endregion Mouse / keyboard mode

  #region Start with Windows

  private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
  private const string RunValueName = "SempreOnline";

  private static bool IsStartWithWindowsEnabled ()
  {
    using var key = Registry.CurrentUser.OpenSubKey (RunKeyPath, false);
    return key?.GetValue (RunValueName) is string;
  }

  private void cbStartWithWindows_CheckedChanged (object? sender, EventArgs e)
  {
    if (this._initializing)
      return;

    if (this.cbStartWithWindows.Checked)
      WriteStartWithWindowsEntry ();
    else
    {
      using var key = Registry.CurrentUser.CreateSubKey (RunKeyPath, true);
      key.DeleteValue (RunValueName, false);
    }
  }

  /// <summary>
  ///     Points the Run entry at this exe. Start already active ("--jiggle"), like Caffeine; whether it starts
  ///     hidden follows "Start minimized". Also called at startup, so moving the portable exe keeps it working.
  /// </summary>
  private static void WriteStartWithWindowsEntry ()
  {
    var exe = Environment.ProcessPath ?? Application.ExecutablePath;
    using var key = Registry.CurrentUser.CreateSubKey (RunKeyPath, true);
    key.SetValue (RunValueName, $"\"{exe}\" --jiggle");
  }

  #endregion Start with Windows

  #region Do the Jiggle!

  protected (int deltax, int deltay)[] Pattern = null!;
  protected int Step = 0;

  private bool _workstationLocked;

  /// <summary>
  ///     Whether the mouse should currently be jiggled, taking into account both the user's "Jiggling?"
  ///     setting and whether jiggling is being suppressed because the workstation is locked.
  /// </summary>
  private bool JigglingActive => this.cbJiggling.Checked && !(this.RespectLockedState && this._workstationLocked);

  private void cbJiggling_CheckedChanged (object sender, EventArgs e)
  {
    this.UpdateJigglingState ();
    this.UpdateTrayMenu ();
    this.UpdateNotificationAreaText ();
  }

  /// <summary>
  ///     Applies <see cref="JigglingActive" /> to the timer and execution state, without touching
  ///     <c>cbJiggling.Checked</c> itself, so the checkbox (and the tray icon/menu it drives) always
  ///     reflects the user's actual setting rather than a transient lock-induced pause.
  /// </summary>
  private void UpdateJigglingState ()
  {
    if (this.JigglingActive)
      Helpers.StayAwake ();
    else
      Helpers.AllowSleep ();

    this.Step = 0;
    this.jiggleTimer.Enabled = this.JigglingActive;
  }

  /// <summary>
  ///     Forces <see cref="jiggleTimer" /> to stop and restart (rather than just reapplying its current
  ///     <c>Enabled</c> value, which is a no-op if it hasn't changed) and re-asserts the execution state.
  ///     On some Modern Standby (S0 low-power idle) laptops, display-off can silently stop WM_TIMER
  ///     delivery and drop the execution-state request without the process ever being told it happened;
  ///     a genuine resume broadcast is the one reliable signal that it's safe, and worth it, to recover.
  /// </summary>
  private void RestartJiggleTimerIfActive ()
  {
    this.jiggleTimer.Enabled = false;
    this.UpdateJigglingState ();
  }

  private void UpdateTrayMenu ()
  {
    this.trayMenu.Items[1].Visible = !this.cbJiggling.Checked;
    this.trayMenu.Items[2].Visible = this.cbJiggling.Checked;
  }

  private void jiggleTimer_Tick (object sender, EventArgs e)
  {
    // Re-assert on every tick rather than relying on the one call made when jiggling started: cheap,
    // and guards against the execution-state request silently lapsing (observed on some Modern Standby
    // hardware) without our ever being notified.
    Helpers.StayAwake ();

    // Keyboard mode: just press F15 (no mouse movement at all), like Caffeine.
    if (this.KeyboardMode)
    {
      // "Random" is a mouse-only option, so the keyboard always uses the fixed interval.
      Helpers.PressF15 ();
      this.jiggleTimer.Interval = this.JigglePeriod * 1000;
      return;
    }

    // Don't jiggle if the user has moved the mouse since the last jiggle, to avoid interfering with user input.
    if (Helpers.HasMouseMoved ())
    {
      return;
    }

    if (this.Step >= this.Pattern.Length)
      this.Step = 0;

    var (deltax, deltay) = this.Pattern[this.Step];
    this.Step++;

    if (this.Step >= this.Pattern.Length)
      this.Step = 0;

    Helpers.Jiggle (deltax, deltay);

    Helpers.UpdateMousePosition ();

    if (this.RandomTimer)
    {
      var newInterval = Random.Shared.Next(1, this.JigglePeriod + 1) * 1000;
      this.lbPeriod.Text = string.Format (GetResourceString ("MainForm_PeriodValueFormat"), newInterval / 1000);
      this.jiggleTimer.Interval = newInterval;
    }
    else
      this.jiggleTimer.Interval = this.JigglePeriod * 1000;
  }

  #endregion Do the Jiggle!

  private void SystemEvents_SessionSwitch (object sender, SessionSwitchEventArgs e)
  {
    if (e.Reason != SessionSwitchReason.SessionLock && e.Reason != SessionSwitchReason.SessionUnlock)
      return;

    if (this.IsDisposed)
      return;

    // SetThreadExecutionState (called from UpdateJigglingState via Helpers.StayAwake/AllowSleep) is
    // per-thread, so it must be set and cleared from the same (UI) thread. SystemEvents raises this
    // event on its own thread, so marshal to the UI thread before touching it.
    if (this.InvokeRequired)
    {
      this.BeginInvoke (new Action<object, SessionSwitchEventArgs> (this.SystemEvents_SessionSwitch), sender, e);
      return;
    }

    this._workstationLocked = e.Reason == SessionSwitchReason.SessionLock;

    if (this.RespectLockedState)
      this.UpdateJigglingState ();
  }

  #region Minimize and restore

  private void niTray_DoubleClick (object sender, EventArgs e) => this.RestoreFromTray ();

  // A single left click on the notification-area icon opens the window (right click still shows the menu).
  private void niTray_MouseClick (object? sender, MouseEventArgs e)
  {
    if (e.Button == MouseButtons.Left)
      this.RestoreFromTray ();
  }

  private void MinimizeToTray ()
  {
    this.Visible = false;
    this.ShowInTaskbar = false;
    this.niTray.Visible = true;

    this.UpdateNotificationAreaText ();
  }

  private void RestoreFromTray ()
  {
    this.Visible = true;
    this.ShowInTaskbar = true;
    if (this.WindowState == FormWindowState.Minimized)
      this.WindowState = FormWindowState.Normal;
    this.Activate ();
    // The notification-area icon stays visible while the window is open.
  }

  #endregion Minimize and restore

  #region Settings property backing fields

  private int _jigglePeriod;

  private bool _minimizeOnStartup;

  private bool _randomTimer;

  private JiggleMode _jiggleMode;

  private int _jiggleDistance;

  private bool _respectLockedState;

  #endregion Settings property backing fields

  #region Settings properties

  [DesignerSerializationVisibility (DesignerSerializationVisibility.Hidden)]

  public bool MinimizeOnStartup
  {
    get => this._minimizeOnStartup;
    set
    {
      this._minimizeOnStartup = value;
      Settings.Default.MinimizeOnStartup = value;
      Settings.Default.Save ();
      this.OnPropertyChanged (nameof (this.MinimizeOnStartup));
    }
  }

  [DesignerSerializationVisibility (DesignerSerializationVisibility.Hidden)]

  public bool RandomTimer
  {
    get => this._randomTimer;
    set
    {
      this._randomTimer = value;
      Settings.Default.RandomTimer = value;
      Settings.Default.Save ();
      this.OnPropertyChanged (nameof (this.RandomTimer));
    }
  }

  [DesignerSerializationVisibility (DesignerSerializationVisibility.Hidden)]

  public JiggleMode JiggleMode
  {
    get => this._jiggleMode;
    set
    {
      // Validate that the value is a defined enum value
      if (!Enum.IsDefined (value))
        throw new ArgumentOutOfRangeException (nameof (value), value, GetResourceString ("Error_InvalidJiggleModeValue"));

      this._jiggleMode = value;
      Settings.Default.JiggleMode = value.ToString ();
      Settings.Default.Save ();
      this.OnPropertyChanged (nameof (this.JiggleMode));
    }
  }

  [DesignerSerializationVisibility (DesignerSerializationVisibility.Hidden)]

  public int JigglePeriod
  {
    get => this._jigglePeriod;
    set
    {
      this._jigglePeriod = value;
      Settings.Default.JigglePeriod = value;
      Settings.Default.Save ();

      this.jiggleTimer.Interval = value * 1000;
      this.lbPeriod.Text = string.Format (GetResourceString ("MainForm_PeriodValueFormat"), value);

      this.OnPropertyChanged (nameof (this.JigglePeriod));
    }
  }

  [DesignerSerializationVisibility (DesignerSerializationVisibility.Hidden)]

  public int JiggleDistance
  {
    get => this._jiggleDistance;
    set
    {
      this._jiggleDistance = value;
      Settings.Default.JiggleDistance = value;
      Settings.Default.Save ();

      JigglePatterns.UpdatePatterns (value);

      this.Pattern = this.JiggleMode switch
      {
        JiggleMode.Normal => JigglePatterns.Normal,
        JiggleMode.Zen => JigglePatterns.Zen,
        JiggleMode.Circle => JigglePatterns.Circle,
        JiggleMode.Linear => JigglePatterns.Linear,
        _ => throw new ArgumentOutOfRangeException (null, this.JiggleMode, GetResourceString ("Error_NoPatternForMode"))
      };

      this.OnPropertyChanged (nameof (this.JiggleDistance));
    }
  }

  [DesignerSerializationVisibility (DesignerSerializationVisibility.Hidden)]

  public bool RespectLockedState
  {
    get => this._respectLockedState;
    set
    {
      this._respectLockedState = value;
      Settings.Default.RespectLockedState = value;
      Settings.Default.Save ();
      this.OnPropertyChanged (nameof (this.RespectLockedState));

      this.UpdateJigglingState ();
    }
  }

  private void OnPropertyChanged (string propertyName) => PropertyChanged?.Invoke (this, new PropertyChangedEventArgs (propertyName));

  public event PropertyChangedEventHandler? PropertyChanged;

  #endregion Settings properties

  #region Minimize on start

  private bool _firstShown = true;

  private void MainForm_Shown (object sender, EventArgs e)
  {
    if (this._firstShown && this.MinimizeOnStartup)
      this.MinimizeToTray ();

    this._firstShown = false;
  }

  #endregion
}
