using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MacKeys
{
    internal static class Program
    {
        private const string MutexName = "Global\\MacKeys_SingleInstance_v1";

        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MacKeysContext());
            }
        }
    }

    internal enum ModifierMode
    {
        // Exact Mac-mode keyboard: LWin (left of Space) + RAlt/RWin (right of Space) = Cmd; LAlt = Option
        MacKeyboard = 0,
        // Standard Win-mode keyboard: LAlt (left of Space) + RAlt/RWin (right of Space) = Cmd; LWin = Win
        WinKeyboard = 1,
        // All four keys (LWin, LAlt, RAlt, RWin) = Cmd
        AllModifiers = 2
    }

    internal sealed class MacKeysContext : ApplicationContext
    {
        // Hook & message constants
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;

        // Virtual keys
        private const uint VK_TAB = 0x09;
        private const uint VK_SPACE = 0x20;
        private const uint VK_PRIOR = 0x21;
        private const uint VK_NEXT = 0x22;
        private const uint VK_END = 0x23;
        private const uint VK_HOME = 0x24;
        private const uint VK_LEFT = 0x25;
        private const uint VK_UP = 0x26;
        private const uint VK_RIGHT = 0x27;
        private const uint VK_DOWN = 0x28;
        private const uint VK_INSERT = 0x2D;
        private const uint VK_DELETE = 0x2E;
        private const uint VK_LWIN = 0x5B;
        private const uint VK_RWIN = 0x5C;
        private const uint VK_F4 = 0x73;
        private const uint VK_LSHIFT = 0xA0;
        private const uint VK_RSHIFT = 0xA1;
        private const uint VK_LCONTROL = 0xA2;
        private const uint VK_RCONTROL = 0xA3;
        private const uint VK_LMENU = 0xA4;
        private const uint VK_RMENU = 0xA5;

        // SendInput constants
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint MAPVK_VK_TO_VSC = 0;
        private static readonly UIntPtr MAGIC_EXTRA_INFO = new UIntPtr(0x4D41434B); // "MACK"

        // Known game process names (used when AutoPauseGames is enabled)
        private static readonly HashSet<string> ExcludedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dota2", "cs2", "csgo", "hl2", "deadlock", "project8", "l4d2", "tf_win64", "portal2", "garrysmod",
            "valorant", "valorant-win64-shipping",
            "league of legends", "riotclientservices",
            "overwatch", "r5apex", "tslgame", "fortniteclient-win64-shipping",
            "eldenring", "sekiro", "darksoulsiii", "armoredcore6",
            "cyberpunk2077", "witcher3", "gta5", "rdr2", "bg3", "bg3_dx11", "helldivers2",
            "javaw", "minecraft.windows", "robloxplayerbeta",
            "rustclient", "escapefromtarkov", "dayz_x64", "rainbowsix", "aces",
            "pathofexile", "pathofexilesteam", "pathofexile_x64", "pathofexile_x64steam",
            "wow", "wowclassic", "diablo iv", "bf2042", "cod", "warzone",
            "warframe", "warframe.x64", "destiny2", "genshinimpact", "starrail", "zenlesszonezero",
            "worldoftanks", "worldofwarships", "rocketleague", "palworld", "valheim",
            "factorio", "terraria", "rimworldwin64", "hoi4", "eu4", "ck3", "stellaris", "civ6",
            "hades", "hades2", "hollow_knight"
        };

        // Never auto-pause in browsers / desktop shell / editors even in fullscreen
        private static readonly HashSet<string> NeverExcludeProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "zen", "firefox", "chrome", "msedge", "opera", "brave", "vivaldi", "browser",
            "explorer", "code", "devenv", "windowsterminal", "telegram", "discord", "vlc", "mpv"
        };

        // UI & config
        private readonly NotifyIcon _trayIcon;
        private readonly ToolStripMenuItem _enabledMenuItem;
        private readonly ToolStripMenuItem _gamePauseMenuItem;
        private readonly ToolStripMenuItem _macArrowsMenuItem;
        private readonly ToolStripMenuItem _cmdSpaceLayoutMenuItem;
        private readonly ToolStripMenuItem _modeMacItem;
        private readonly ToolStripMenuItem _modeWinItem;
        private readonly ToolStripMenuItem _modeAllItem;
        private readonly string _settingsPath;
        private readonly Icon _activeIcon;
        private readonly Icon _pausedIcon;

        private LowLevelKeyboardProc _hookDelegate;
        private IntPtr _hookId = IntPtr.Zero;

        private bool _enabled = true;
        private bool _autoPauseGames = true;
        private bool _macArrowsEnabled = true;
        private bool _cmdSpaceLayoutEnabled = true;
        private ModifierMode _mode = ModifierMode.AllModifiers;

        // Physical modifier tracking (excluding our own synthetic events)
        private bool _lCtrlPhysDown;
        private bool _rCtrlPhysDown;
        private bool _lShiftPhysDown;
        private bool _rShiftPhysDown;
        private int _lCtrlPhysDownTick;
        private int _rCtrlPhysDownTick;
        private int _lShiftPhysDownTick;
        private int _rShiftPhysDownTick;

        // Active remapped Cmd triggers
        private readonly HashSet<uint> _activeCmdTriggers = new HashSet<uint>();
        // Triggers passed through natively (when disabled, Ctrl held, or not enabled in current mode)
        private readonly HashSet<uint> _passThroughTriggers = new HashSet<uint>();
        private readonly Dictionary<uint, int> _passThroughDownTicks = new Dictionary<uint, int>();

        // Logical state of our remapped Command session
        private bool _ctrlInjected;           // Synthetic LCtrl currently held down
        private bool _altTabMode;             // Converted to native LAlt for Cmd+Tab window switching
        private bool _f4AltActive;            // Temporarily converted to native LAlt for Cmd+F4
        private bool _ctrlSuspendedForNav;    // Temporarily released LCtrl for Cmd+Left/Right -> Home/End
        private bool _cmdShiftChordArmed;     // Armed when Cmd+Shift (or Shift+Cmd) pressed with no other key
        private bool _otherKeyDuringShift;    // Tracks if another key was pressed while Shift was held
        private bool _swallowedSpace;         // Tracks swallowed Space key-up for Cmd+Space
        private readonly Dictionary<uint, uint> _activeNavKeys = new Dictionary<uint, uint>();

        // UI-thread timers for lock-free layout switch fallback & hook/state health
        private readonly System.Windows.Forms.Timer _layoutVerifyTimer;
        private readonly System.Windows.Forms.Timer _layoutFallbackUpTimer;
        private readonly System.Windows.Forms.Timer _stateGuardTimer;
        private readonly System.Windows.Forms.Timer _hookWatchdogTimer;
        private uint _pendingLayoutTid;
        private IntPtr _pendingLayoutBeforeHkl;
        private bool _fallbackRestoreCtrl;
        private readonly bool _selfIsElevated;
        private int _lastHookEventTick;
        private int _lastHookInstallTick;

        // Cached foreground window exclusion check
        private IntPtr _lastHwnd = IntPtr.Zero;
        private bool _lastHwndExcluded;

        public MacKeysContext()
        {
            string appDir = Path.GetDirectoryName(Application.ExecutablePath) ?? Environment.CurrentDirectory;
            _settingsPath = Path.Combine(appDir, "settings.ini");
            _selfIsElevated = IsProcessElevated((uint)Process.GetCurrentProcess().Id);
            LoadSettings();

            _activeIcon = CreateTrayIcon(true);
            _pausedIcon = CreateTrayIcon(false);

            _layoutVerifyTimer = new System.Windows.Forms.Timer { Interval = 45 };
            _layoutVerifyTimer.Tick += OnLayoutVerifyTick;

            _layoutFallbackUpTimer = new System.Windows.Forms.Timer { Interval = 25 };
            _layoutFallbackUpTimer.Tick += OnLayoutFallbackUpTick;

            _stateGuardTimer = new System.Windows.Forms.Timer { Interval = 300 };
            _stateGuardTimer.Tick += OnStateGuardTick;
            _stateGuardTimer.Start();

            _hookWatchdogTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            _hookWatchdogTimer.Tick += OnHookWatchdogTick;
            _hookWatchdogTimer.Start();

            var menu = new ContextMenuStrip();

            _enabledMenuItem = new ToolStripMenuItem("Active (Mac Layout ON)", null, OnToggleEnabled)
            {
                Checked = _enabled
            };
            menu.Items.Add(_enabledMenuItem);

            menu.Items.Add(new ToolStripSeparator());

            _modeMacItem = new ToolStripMenuItem("Mac mode: LWin + RAlt + RWin (LAlt = Option)", null, (s, e) => SetMode(ModifierMode.MacKeyboard));
            _modeWinItem = new ToolStripMenuItem("Win mode: LAlt + RAlt + RWin (LWin = Win)", null, (s, e) => SetMode(ModifierMode.WinKeyboard));
            _modeAllItem = new ToolStripMenuItem("All Cmd: LWin + LAlt + RAlt + RWin", null, (s, e) => SetMode(ModifierMode.AllModifiers));

            menu.Items.Add(_modeMacItem);
            menu.Items.Add(_modeWinItem);
            menu.Items.Add(_modeAllItem);

            menu.Items.Add(new ToolStripSeparator());

            _cmdSpaceLayoutMenuItem = new ToolStripMenuItem("Cmd + Space = Switch layout", null, OnToggleCmdSpaceLayout)
            {
                Checked = _cmdSpaceLayoutEnabled
            };
            menu.Items.Add(_cmdSpaceLayoutMenuItem);

            _macArrowsMenuItem = new ToolStripMenuItem("Cmd + Arrows = Home / End", null, OnToggleMacArrows)
            {
                Checked = _macArrowsEnabled
            };
            menu.Items.Add(_macArrowsMenuItem);

            _gamePauseMenuItem = new ToolStripMenuItem("Auto-pause in Steam / games", null, OnToggleGamePause)
            {
                Checked = _autoPauseGames
            };
            menu.Items.Add(_gamePauseMenuItem);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Reset / Reinstall Hook", null, OnResetHook));
            menu.Items.Add(new ToolStripMenuItem("Exit", null, OnExit));

            _trayIcon = new NotifyIcon
            {
                Icon = _enabled ? _activeIcon : _pausedIcon,
                ContextMenuStrip = menu,
                Visible = true,
                Text = "MacKeys: ON (Mac Layout)"
            };
            _trayIcon.DoubleClick += OnToggleEnabled;

            UpdateMenuChecks();
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            InstallHook();
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            ReleaseAllState();
            if (e.Reason == SessionSwitchReason.SessionUnlock ||
                e.Reason == SessionSwitchReason.ConsoleConnect ||
                e.Reason == SessionSwitchReason.RemoteConnect)
            {
                ReinstallHook();
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            ReleaseAllState();
            if (e.Mode == PowerModes.Resume)
            {
                ReinstallHook();
            }
        }

        private void OnResetHook(object sender, EventArgs e)
        {
            ReinstallHook();
        }

        private void InstallHook()
        {
            if (_hookId != IntPtr.Zero) return;
            _hookDelegate = HookCallback;
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr moduleHandle = curModule != null ? GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
                _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookDelegate, moduleHandle, 0);
            }
            int now = Environment.TickCount;
            _lastHookInstallTick = now;
            _lastHookEventTick = now;
        }

        private void ReinstallHook()
        {
            UninstallHook();
            InstallHook();
        }

        private void UninstallHook()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
            ReleaseAllState();
        }

        private bool IsPotentialTriggerVk(uint vk)
        {
            return vk == VK_LWIN || vk == VK_RWIN || vk == VK_LMENU || vk == VK_RMENU;
        }

        private bool IsTriggerKeyEnabled(uint vk)
        {
            switch (_mode)
            {
                case ModifierMode.MacKeyboard:
                    // Left of Space (LWin) and Right of Space (RAlt / RWin) = Command; LAlt stays Option/Alt!
                    return vk == VK_LWIN || vk == VK_RWIN || vk == VK_RMENU;
                case ModifierMode.WinKeyboard:
                    return vk == VK_LMENU || vk == VK_RMENU || vk == VK_RWIN;
                case ModifierMode.AllModifiers:
                default:
                    return vk == VK_LWIN || vk == VK_RWIN || vk == VK_LMENU || vk == VK_RMENU;
            }
        }

        private bool IsForegroundExcluded()
        {
            if (!_autoPauseGames) return false;

            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;
            if (hwnd == _lastHwnd) return _lastHwndExcluded;

            _lastHwnd = hwnd;
            _lastHwndExcluded = false;

            try
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return false;

                string path = TryGetProcessPathById(pid);
                if (!string.IsNullOrEmpty(path))
                {
                    string procName = Path.GetFileNameWithoutExtension(path);
                    if (!string.IsNullOrEmpty(procName) && NeverExcludeProcessNames.Contains(procName))
                    {
                        _lastHwndExcluded = false;
                        return false;
                    }

                    if (!string.IsNullOrEmpty(procName) && ExcludedProcessNames.Contains(procName))
                    {
                        _lastHwndExcluded = true;
                        return true;
                    }

                    if (path.IndexOf("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\Epic Games\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\Riot Games\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\Battle.net\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\Ubisoft Game Launcher\\games\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\EA Games\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\Origin Games\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\GOG Games\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\GOG Galaxy\\Games\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("\\XboxGames\\", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _lastHwndExcluded = true;
                        return true;
                    }
                }

                // Fallback: detect any exclusive Direct3D/Vulkan fullscreen game regardless of install path
                int notifyState;
                if (SHQueryUserNotificationState(out notifyState) == 0 && notifyState == QUNS_RUNNING_D3D_FULL_SCREEN)
                {
                    _lastHwndExcluded = true;
                    return true;
                }
            }
            catch
            {
            }

            return _lastHwndExcluded;
        }

        private static string TryGetProcessPathById(uint pid)
        {
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return null;

                var sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                {
                    return sb.ToString();
                }
            }
            catch
            {
            }
            finally
            {
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
            return null;
        }

        private static bool IsProcessElevated(uint pid)
        {
            if (pid == 0) return false;
            IntPtr hProc = IntPtr.Zero;
            IntPtr hToken = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero)
                {
                    return Marshal.GetLastWin32Error() == 5; // ERROR_ACCESS_DENIED
                }
                if (!OpenProcessToken(hProc, TOKEN_QUERY, out hToken))
                {
                    return Marshal.GetLastWin32Error() == 5;
                }
                uint elevation = 0;
                uint retLen = 0;
                if (GetTokenInformation(hToken, TokenElevation, out elevation, 4, out retLen))
                {
                    return elevation != 0;
                }
            }
            catch
            {
            }
            finally
            {
                if (hToken != IntPtr.Zero) CloseHandle(hToken);
                if (hProc != IntPtr.Zero) CloseHandle(hProc);
            }
            return false;
        }

        private static bool IsKeyDownAsync(uint vk)
        {
            return (GetAsyncKeyState((int)vk) & 0x8000) != 0;
        }

        private void ReconcilePassedThroughModifiers()
        {
            int now = Environment.TickCount;

            if (_lCtrlPhysDown && !_ctrlInjected && unchecked(now - _lCtrlPhysDownTick) > 50 && !IsKeyDownAsync(VK_LCONTROL))
            {
                _lCtrlPhysDown = false;
            }
            if (_rCtrlPhysDown && unchecked(now - _rCtrlPhysDownTick) > 50 && !IsKeyDownAsync(VK_RCONTROL))
            {
                _rCtrlPhysDown = false;
            }
            if (_lShiftPhysDown && !_layoutFallbackUpTimer.Enabled && unchecked(now - _lShiftPhysDownTick) > 50 && !IsKeyDownAsync(VK_LSHIFT))
            {
                _lShiftPhysDown = false;
            }
            if (_rShiftPhysDown && unchecked(now - _rShiftPhysDownTick) > 50 && !IsKeyDownAsync(VK_RSHIFT))
            {
                _rShiftPhysDown = false;
            }

            if (_passThroughTriggers.Count > 0)
            {
                List<uint> stale = null;
                foreach (uint tvk in _passThroughTriggers)
                {
                    if (tvk == VK_LMENU && (_altTabMode || _f4AltActive || _layoutFallbackUpTimer.Enabled))
                    {
                        continue;
                    }
                    int downTick;
                    if (_passThroughDownTicks.TryGetValue(tvk, out downTick) && unchecked(now - downTick) <= 50)
                    {
                        continue;
                    }
                    if (!IsKeyDownAsync(tvk))
                    {
                        if (stale == null) stale = new List<uint>(2);
                        stale.Add(tvk);
                    }
                }
                if (stale != null)
                {
                    for (int i = 0; i < stale.Count; i++)
                    {
                        _passThroughTriggers.Remove(stale[i]);
                        _passThroughDownTicks.Remove(stale[i]);
                    }
                }
            }
        }

        private void OnStateGuardTick(object sender, EventArgs e)
        {
            if (!_enabled) return;
            if (_activeCmdTriggers.Count == 0 && !_ctrlInjected && !_altTabMode && !_f4AltActive && !_ctrlSuspendedForNav)
            {
                return;
            }

            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
            {
                // Secure desktop (UAC / Lock / Ctrl+Alt+Del)
                ReleaseAllState();
                return;
            }

            if (!_altTabMode && IsForegroundExcluded())
            {
                ReleaseAllState();
                return;
            }

            if (!_selfIsElevated)
            {
                uint pid;
                GetWindowThreadProcessId(fg, out pid);
                if (pid != 0 && IsProcessElevated(pid))
                {
                    // UIPI prevents non-elevated hooks from receiving KeyUp in elevated windows (e.g. Task Manager)
                    ReleaseAllState();
                }
            }
        }

        private void OnHookWatchdogTick(object sender, EventArgs e)
        {
            if (!_enabled) return;

            if (_hookId == IntPtr.Zero)
            {
                InstallHook();
                return;
            }

            // Only consider silent-unhook recovery when completely idle (no active chords)
            if (_activeCmdTriggers.Count > 0 || _passThroughTriggers.Count > 0 ||
                _ctrlInjected || _altTabMode || _f4AltActive || _ctrlSuspendedForNav)
            {
                return;
            }

            int now = Environment.TickCount;
            if (unchecked(now - _lastHookInstallTick) < 300000)
            {
                return;
            }

            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref lii)) return;

            int lastInputTick = unchecked((int)lii.dwTime);
            int idleMs = unchecked(now - lastInputTick);
            if (idleMs < 2000) return; // Don't reinstall mid-typing

            if (unchecked(lastInputTick - _lastHookEventTick) > 30000)
            {
                ReinstallHook();
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
            {
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            KBDLLHOOKSTRUCT info = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));

            // Ignore our own synthetic injections
            if (info.dwExtraInfo == MAGIC_EXTRA_INFO)
            {
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            int msg = wParam.ToInt32();
            bool isKeyDown = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
            bool isKeyUp = (msg == WM_KEYUP || msg == WM_SYSKEYUP);
            if (!isKeyDown && !isKeyUp)
            {
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            _lastHookEventTick = Environment.TickCount;

            uint vk = info.vkCode;

            // 1. Track physical Ctrl (always stays native Ctrl)
            if (vk == VK_LCONTROL)
            {
                _lCtrlPhysDown = isKeyDown;
                if (isKeyDown)
                {
                    _lCtrlPhysDownTick = Environment.TickCount;
                    _cmdShiftChordArmed = false;
                }
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }
            if (vk == VK_RCONTROL)
            {
                _rCtrlPhysDown = isKeyDown;
                if (isKeyDown)
                {
                    _rCtrlPhysDownTick = Environment.TickCount;
                    _cmdShiftChordArmed = false;
                }
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            // 2. Track physical Shift (always passed through; arms Cmd+Shift layout switch)
            if (vk == VK_LSHIFT || vk == VK_RSHIFT)
            {
                bool wasShiftDown = _lShiftPhysDown || _rShiftPhysDown;
                if (vk == VK_LSHIFT)
                {
                    _lShiftPhysDown = isKeyDown;
                    if (isKeyDown) _lShiftPhysDownTick = Environment.TickCount;
                }
                else
                {
                    _rShiftPhysDown = isKeyDown;
                    if (isKeyDown) _rShiftPhysDownTick = Environment.TickCount;
                }
                bool isShiftDown = _lShiftPhysDown || _rShiftPhysDown;

                if (isKeyDown)
                {
                    if (!wasShiftDown)
                    {
                        _otherKeyDuringShift = false;
                        if (_activeCmdTriggers.Count > 0 && !_altTabMode && !_f4AltActive && !_ctrlSuspendedForNav)
                        {
                            _cmdShiftChordArmed = true;
                        }
                    }
                }
                else // Shift UP
                {
                    if (!isShiftDown && _cmdShiftChordArmed)
                    {
                        _cmdShiftChordArmed = false;
                        TriggerLayoutSwitch();
                    }
                    if (!isShiftDown)
                    {
                        _otherKeyDuringShift = false;
                    }
                }
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            // 3. Handle potential Command trigger keys (LWin, RWin, LAlt, RAlt)
            if (IsPotentialTriggerVk(vk))
            {
                if (isKeyDown)
                {
                    ReconcilePassedThroughModifiers();

                    if (_passThroughTriggers.Contains(vk))
                    {
                        return CallNextHookEx(_hookId, nCode, wParam, lParam);
                    }

                    if (_activeCmdTriggers.Contains(vk))
                    {
                        // Suppress hardware auto-repeat of held Cmd key
                        return (IntPtr)1;
                    }

                    // Pass through natively if paused, not a Cmd key in current mode, Ctrl is held (e.g. Ctrl+Alt+Del),
                    // or another native non-Cmd modifier (like LAlt/Option in Mac mode) is held.
                    bool shouldPassThrough =
                        !_enabled ||
                        !IsTriggerKeyEnabled(vk) ||
                        _lCtrlPhysDown || _rCtrlPhysDown ||
                        _passThroughTriggers.Count > 0 ||
                        IsForegroundExcluded();

                    if (shouldPassThrough)
                    {
                        _passThroughTriggers.Add(vk);
                        _passThroughDownTicks[vk] = Environment.TickCount;
                        return CallNextHookEx(_hookId, nCode, wParam, lParam);
                    }

                    // True Mac Command behavior: suppress physical trigger immediately and hold LCtrl!
                    bool wasEmpty = (_activeCmdTriggers.Count == 0);
                    _activeCmdTriggers.Add(vk);

                    if (wasEmpty)
                    {
                        if (!_ctrlInjected && !_altTabMode && !_f4AltActive && !_ctrlSuspendedForNav)
                        {
                            SendKey(VK_LCONTROL, false, false);
                            _ctrlInjected = true;
                        }

                        if ((_lShiftPhysDown || _rShiftPhysDown) && !_otherKeyDuringShift)
                        {
                            _cmdShiftChordArmed = true;
                        }
                    }

                    return (IntPtr)1;
                }
                else // Trigger UP
                {
                    if (_passThroughTriggers.Remove(vk))
                    {
                        _passThroughDownTicks.Remove(vk);
                        return CallNextHookEx(_hookId, nCode, wParam, lParam);
                    }

                    if (_activeCmdTriggers.Remove(vk))
                    {
                        if (_activeCmdTriggers.Count == 0)
                        {
                            bool shouldSwitchLayout = _cmdShiftChordArmed;
                            _cmdShiftChordArmed = false;

                            if (_altTabMode)
                            {
                                SendKey(VK_LMENU, true, false);
                                _altTabMode = false;
                            }
                            if (_f4AltActive)
                            {
                                SendKey(VK_LMENU, true, false);
                                _f4AltActive = false;
                            }
                            if (_ctrlInjected)
                            {
                                if (!_lCtrlPhysDown)
                                {
                                    SendKey(VK_LCONTROL, true, false);
                                }
                                _ctrlInjected = false;
                            }
                            _ctrlSuspendedForNav = false;

                            if (shouldSwitchLayout)
                            {
                                TriggerLayoutSwitch();
                            }
                        }
                        return (IntPtr)1;
                    }

                    return CallNextHookEx(_hookId, nCode, wParam, lParam);
                }
            }

            // 4. Handle KeyUp for special remapped keys
            if (isKeyUp)
            {
                if (vk == VK_SPACE && _swallowedSpace)
                {
                    _swallowedSpace = false;
                    return (IntPtr)1;
                }

                if (vk == VK_F4 && _f4AltActive)
                {
                    var inputs = new List<INPUT>(3);
                    inputs.Add(CreateKeyInput(VK_F4, true, false));
                    inputs.Add(CreateKeyInput(VK_LMENU, true, false));
                    _f4AltActive = false;
                    if (_activeCmdTriggers.Count > 0 && !_ctrlInjected)
                    {
                        inputs.Add(CreateKeyInput(VK_LCONTROL, false, false));
                        _ctrlInjected = true;
                    }
                    SendInputs(inputs);
                    return (IntPtr)1;
                }

                uint mappedNavVk;
                if (_activeNavKeys.TryGetValue(vk, out mappedNavVk))
                {
                    _activeNavKeys.Remove(vk);
                    var inputs = new List<INPUT>(2);
                    inputs.Add(CreateKeyInput(mappedNavVk, true, IsExtendedVk(mappedNavVk)));
                    if (_activeNavKeys.Count == 0 && _ctrlSuspendedForNav)
                    {
                        _ctrlSuspendedForNav = false;
                        if (_activeCmdTriggers.Count > 0 && !_ctrlInjected && !_altTabMode && !_f4AltActive)
                        {
                            inputs.Add(CreateKeyInput(VK_LCONTROL, false, false));
                            _ctrlInjected = true;
                        }
                    }
                    SendInputs(inputs);
                    return (IntPtr)1;
                }

                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            // 5. Non-modifier KeyDown
            _cmdShiftChordArmed = false;
            if (_lShiftPhysDown || _rShiftPhysDown)
            {
                _otherKeyDuringShift = true;
            }

            if (_activeCmdTriggers.Count == 0)
            {
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            // While in native Alt+Tab switcher, pass Tab, Arrows, Esc, etc. straight through!
            if (_altTabMode)
            {
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            // Special Case A: Cmd + Tab -> native Windows Alt + Tab (NOT Win+Tab!)
            if (vk == VK_TAB)
            {
                if (_ctrlInjected)
                {
                    SendKey(VK_LCONTROL, true, false);
                    _ctrlInjected = false;
                }
                var inputs = new List<INPUT>(2);
                inputs.Add(CreateKeyInput(VK_LMENU, false, false));
                inputs.Add(CreateKeyInput(VK_TAB, false, false));
                _altTabMode = true;
                SendInputs(inputs);
                return (IntPtr)1;
            }

            // Special Case B: Cmd + Space -> switch keyboard layout (RU <-> EN)
            if (vk == VK_SPACE && _cmdSpaceLayoutEnabled)
            {
                ReconcilePassedThroughModifiers();
                if (!_lShiftPhysDown && !_rShiftPhysDown)
                {
                    if (!_swallowedSpace)
                    {
                        _swallowedSpace = true;
                        TriggerLayoutSwitch();
                    }
                    return (IntPtr)1;
                }
            }

            // Special Case C: Cmd + F4 -> native Alt + F4
            if (vk == VK_F4)
            {
                var inputs = new List<INPUT>(3);
                if (_ctrlInjected)
                {
                    inputs.Add(CreateKeyInput(VK_LCONTROL, true, false));
                    _ctrlInjected = false;
                }
                if (!_f4AltActive)
                {
                    inputs.Add(CreateKeyInput(VK_LMENU, false, false));
                    _f4AltActive = true;
                }
                inputs.Add(CreateKeyInput(VK_F4, false, false));
                SendInputs(inputs);
                return (IntPtr)1;
            }

            // Special Case D: Mac Cmd + Arrow navigation
            if (_macArrowsEnabled)
            {
                if (vk == VK_LEFT || vk == VK_RIGHT)
                {
                    uint target = (vk == VK_LEFT) ? VK_HOME : VK_END;
                    var inputs = new List<INPUT>(2);
                    if (_ctrlInjected)
                    {
                        inputs.Add(CreateKeyInput(VK_LCONTROL, true, false));
                        _ctrlInjected = false;
                        _ctrlSuspendedForNav = true;
                    }
                    inputs.Add(CreateKeyInput(target, false, true));
                    _activeNavKeys[vk] = target;
                    SendInputs(inputs);
                    return (IntPtr)1;
                }

                if (vk == VK_UP || vk == VK_DOWN)
                {
                    uint target = (vk == VK_UP) ? VK_HOME : VK_END;
                    var inputs = new List<INPUT>(2);
                    if (!_ctrlInjected)
                    {
                        inputs.Add(CreateKeyInput(VK_LCONTROL, false, false));
                        _ctrlInjected = true;
                        _ctrlSuspendedForNav = false;
                    }
                    inputs.Add(CreateKeyInput(target, false, true));
                    _activeNavKeys[vk] = target;
                    SendInputs(inputs);
                    return (IntPtr)1;
                }
            }

            // Default: LCtrl is ALREADY held down -> pass the key straight through untouched!
            // Works identically to genuine Ctrl+<key> in Zen Browser, T3 Code, Telegram, Games, everywhere!
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private void TriggerLayoutSwitch()
        {
            try
            {
                _layoutVerifyTimer.Stop();
                _layoutFallbackUpTimer.Stop();

                IntPtr fg = GetForegroundWindow();
                uint pid;
                uint tid = (fg != IntPtr.Zero) ? GetWindowThreadProcessId(fg, out pid) : 0;
                IntPtr beforeHkl = (tid != 0) ? GetKeyboardLayout(tid) : IntPtr.Zero;
                IntPtr nextHkl = GetNextKeyboardLayout(beforeHkl);

                if (fg != IntPtr.Zero && nextHkl != IntPtr.Zero)
                {
                    IntPtr focusHwnd = GetFocusWindow(tid);
                    if (focusHwnd != IntPtr.Zero && focusHwnd != fg)
                    {
                        PostMessage(focusHwnd, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, nextHkl);
                    }
                    PostMessage(fg, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, nextHkl);

                    _pendingLayoutTid = tid;
                    _pendingLayoutBeforeHkl = beforeHkl;
                    _layoutVerifyTimer.Start();
                }
                else
                {
                    StartLayoutFallbackPulse();
                }
            }
            catch
            {
            }
        }

        private void OnLayoutVerifyTick(object sender, EventArgs e)
        {
            _layoutVerifyTimer.Stop();
            if (_pendingLayoutTid != 0)
            {
                IntPtr afterHkl = GetKeyboardLayout(_pendingLayoutTid);
                if (afterHkl != _pendingLayoutBeforeHkl)
                {
                    return; // Switched cleanly!
                }
            }
            StartLayoutFallbackPulse();
        }

        private void StartLayoutFallbackPulse()
        {
            _fallbackRestoreCtrl = _ctrlInjected;
            var inputs = new List<INPUT>(3);
            if (_fallbackRestoreCtrl)
            {
                inputs.Add(CreateKeyInput(VK_LCONTROL, true, false));
            }
            inputs.Add(CreateKeyInput(VK_LMENU, false, false));
            inputs.Add(CreateKeyInput(VK_LSHIFT, false, false));
            SendInputs(inputs);
            _layoutFallbackUpTimer.Start();
        }

        private void OnLayoutFallbackUpTick(object sender, EventArgs e)
        {
            _layoutFallbackUpTimer.Stop();
            var inputs = new List<INPUT>(3);
            inputs.Add(CreateKeyInput(VK_LSHIFT, true, false));
            inputs.Add(CreateKeyInput(VK_LMENU, true, false));
            if (_fallbackRestoreCtrl && _activeCmdTriggers.Count > 0 && _ctrlInjected)
            {
                inputs.Add(CreateKeyInput(VK_LCONTROL, false, false));
            }
            _fallbackRestoreCtrl = false;
            SendInputs(inputs);
        }

        private static IntPtr GetNextKeyboardLayout(IntPtr currentHkl)
        {
            int count = GetKeyboardLayoutList(0, null);
            if (count <= 1) return IntPtr.Zero;

            IntPtr[] list = new IntPtr[count];
            int got = GetKeyboardLayoutList(count, list);
            if (got <= 1) return IntPtr.Zero;

            for (int i = 0; i < got; i++)
            {
                if (list[i] == currentHkl)
                {
                    return list[(i + 1) % got];
                }
            }
            return list[0];
        }

        private static IntPtr GetFocusWindow(uint tid)
        {
            if (tid == 0) return IntPtr.Zero;
            var info = new GUITHREADINFO();
            info.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (GetGUIThreadInfo(tid, ref info) && info.hwndFocus != IntPtr.Zero)
            {
                return info.hwndFocus;
            }
            return IntPtr.Zero;
        }

        private void ReleaseAllState()
        {
            _layoutVerifyTimer.Stop();
            _layoutFallbackUpTimer.Stop();

            var inputs = new List<INPUT>();
            foreach (uint mappedVk in _activeNavKeys.Values)
            {
                inputs.Add(CreateKeyInput(mappedVk, true, IsExtendedVk(mappedVk)));
            }
            _activeNavKeys.Clear();

            if (_altTabMode)
            {
                inputs.Add(CreateKeyInput(VK_LMENU, true, false));
                _altTabMode = false;
            }
            if (_f4AltActive)
            {
                inputs.Add(CreateKeyInput(VK_F4, true, false));
                inputs.Add(CreateKeyInput(VK_LMENU, true, false));
                _f4AltActive = false;
            }
            if (_ctrlInjected)
            {
                inputs.Add(CreateKeyInput(VK_LCONTROL, true, false));
                _ctrlInjected = false;
            }

            _ctrlSuspendedForNav = false;
            _cmdShiftChordArmed = false;
            _otherKeyDuringShift = false;
            _swallowedSpace = false;
            _lCtrlPhysDown = false;
            _rCtrlPhysDown = false;
            _lShiftPhysDown = false;
            _rShiftPhysDown = false;
            _activeCmdTriggers.Clear();
            _passThroughTriggers.Clear();
            _passThroughDownTicks.Clear();

            if (inputs.Count > 0)
            {
                SendInputs(inputs);
            }
        }

        private static bool IsExtendedVk(uint vk)
        {
            return vk == VK_RMENU || vk == VK_RCONTROL || vk == VK_LWIN || vk == VK_RWIN ||
                   vk == VK_HOME || vk == VK_END || vk == VK_LEFT || vk == VK_RIGHT ||
                   vk == VK_UP || vk == VK_DOWN || vk == VK_PRIOR || vk == VK_NEXT ||
                   vk == VK_INSERT || vk == VK_DELETE;
        }

        private static INPUT CreateKeyInput(uint vk, bool keyUp, bool extended)
        {
            uint scan = MapVirtualKey(vk, MAPVK_VK_TO_VSC);
            if (vk == VK_LMENU || vk == VK_RMENU) scan = 0x38;
            else if (vk == VK_LCONTROL || vk == VK_RCONTROL) scan = 0x1D;
            else if (vk == VK_LSHIFT) scan = 0x2A;
            else if (vk == VK_RSHIFT) scan = 0x36;
            else if (vk == VK_LWIN) scan = 0x5B;
            else if (vk == VK_RWIN) scan = 0x5C;

            uint flags = 0;
            if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
            if (keyUp) flags |= KEYEVENTF_KEYUP;

            var input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.U.ki = new KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)scan,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = MAGIC_EXTRA_INFO
            };
            return input;
        }

        private static uint SendKey(uint vk, bool keyUp, bool extended)
        {
            INPUT[] arr = new[] { CreateKeyInput(vk, keyUp, extended) };
            return SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
        }

        private static uint SendInputs(List<INPUT> list)
        {
            if (list.Count == 0) return 0;
            INPUT[] arr = list.ToArray();
            return SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(INPUT)));
        }

        private void OnToggleEnabled(object sender, EventArgs e)
        {
            _enabled = !_enabled;
            ReleaseAllState();
            if (_enabled)
            {
                ReinstallHook();
            }
            UpdateMenuChecks();
            SaveSettings();
        }

        private void OnToggleGamePause(object sender, EventArgs e)
        {
            _autoPauseGames = !_autoPauseGames;
            _lastHwnd = IntPtr.Zero;
            UpdateMenuChecks();
            SaveSettings();
        }

        private void OnToggleMacArrows(object sender, EventArgs e)
        {
            _macArrowsEnabled = !_macArrowsEnabled;
            UpdateMenuChecks();
            SaveSettings();
        }

        private void OnToggleCmdSpaceLayout(object sender, EventArgs e)
        {
            _cmdSpaceLayoutEnabled = !_cmdSpaceLayoutEnabled;
            UpdateMenuChecks();
            SaveSettings();
        }

        private void SetMode(ModifierMode mode)
        {
            ReleaseAllState();
            _mode = mode;
            UpdateMenuChecks();
            SaveSettings();
        }

        private void UpdateMenuChecks()
        {
            _enabledMenuItem.Checked = _enabled;
            _enabledMenuItem.Text = _enabled ? "Active (Mac Layout ON)" : "Paused (Mac Layout OFF)";
            _gamePauseMenuItem.Checked = _autoPauseGames;
            _macArrowsMenuItem.Checked = _macArrowsEnabled;
            _cmdSpaceLayoutMenuItem.Checked = _cmdSpaceLayoutEnabled;

            _modeMacItem.Checked = (_mode == ModifierMode.MacKeyboard);
            _modeWinItem.Checked = (_mode == ModifierMode.WinKeyboard);
            _modeAllItem.Checked = (_mode == ModifierMode.AllModifiers);

            _trayIcon.Icon = _enabled ? _activeIcon : _pausedIcon;
            _trayIcon.Text = _enabled ? "MacKeys: ON (Mac Layout)" : "MacKeys: PAUSED";
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(_settingsPath)) return;
                foreach (string line in File.ReadAllLines(_settingsPath))
                {
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string key = line.Substring(0, idx).Trim();
                    string val = line.Substring(idx + 1).Trim();
                    if (key == "Enabled") bool.TryParse(val, out _enabled);
                    else if (key == "AutoPauseGames") bool.TryParse(val, out _autoPauseGames);
                    else if (key == "MacArrows") bool.TryParse(val, out _macArrowsEnabled);
                    else if (key == "CmdSpaceLayout") bool.TryParse(val, out _cmdSpaceLayoutEnabled);
                    else if (key == "Mode")
                    {
                        int m;
                        if (int.TryParse(val, out m) && Enum.IsDefined(typeof(ModifierMode), m))
                            _mode = (ModifierMode)m;
                    }
                }
            }
            catch
            {
            }
        }

        private void SaveSettings()
        {
            try
            {
                File.WriteAllLines(_settingsPath, new[]
                {
                    "Enabled=" + _enabled,
                    "AutoPauseGames=" + _autoPauseGames,
                    "MacArrows=" + _macArrowsEnabled,
                    "CmdSpaceLayout=" + _cmdSpaceLayoutEnabled,
                    "Mode=" + (int)_mode
                });
            }
            catch
            {
            }
        }

        private static Icon CreateTrayIcon(bool active)
        {
            using (var bmp = new Bitmap(16, 16))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Color bg = active ? Color.FromArgb(46, 160, 67) : Color.FromArgb(120, 120, 120);
                using (var brush = new SolidBrush(bg))
                {
                    g.FillEllipse(brush, 1, 1, 14, 14);
                }
                using (var font = new Font("Segoe UI", 8.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var textBrush = new SolidBrush(Color.White))
                {
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString("M", font, textBrush, new RectangleF(0, 0, 16, 16), sf);
                }

                IntPtr hIcon = bmp.GetHicon();
                Icon icon = (Icon)Icon.FromHandle(hIcon).Clone();
                DestroyIcon(hIcon);
                return icon;
            }
        }

        private void OnExit(object sender, EventArgs e)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            UninstallHook();
            _layoutVerifyTimer.Dispose();
            _layoutFallbackUpTimer.Dispose();
            _stateGuardTimer.Dispose();
            _hookWatchdogTimer.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _activeIcon.Dispose();
            _pausedIcon.Dispose();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                UninstallHook();
                _layoutVerifyTimer.Dispose();
                _layoutFallbackUpTimer.Dispose();
                _stateGuardTimer.Dispose();
                _hookWatchdogTimer.Dispose();
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _activeIcon.Dispose();
                _pausedIcon.Dispose();
            }
            base.Dispose(disposing);
        }

        // Win32 interop
        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll")]
        private static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[] lpList);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_QUERY = 0x0008;
        private const int TokenElevation = 20;
        private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass, out uint TokenInformation, uint TokenInformationLength, out uint ReturnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }
}
