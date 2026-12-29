using System.Runtime.InteropServices;

namespace RemoteHost;

internal sealed class MainForm : Form
{
    private const int HotkeyId = 0x52A1;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint VkEnd = 0x23;

    private readonly AppConfig _config;
    private readonly AppState _state = new();
    private readonly ScreenCapture _screen = new();
    private readonly CameraCapture _camera = new();
    private readonly MicrophoneCapture _microphone = new();
    private readonly RemoteServer _server;
    private readonly CloudflareTunnel _tunnel = new();
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _uiTimer;

    private readonly Label _statusLabel = new();
    private readonly Label _addressLabel = new();
    private readonly Label _publicUrlLabel = new();
    private readonly Label _clientLabel = new();
    private readonly Label _cameraStateLabel = new();
    private readonly Label _micStateLabel = new();
    private readonly ProgressBar _micLevelBar = new();
    private readonly Label _hintLabel = new();
    private readonly Label _bannerText = new();
    private readonly TextBox _passwordBox = new();
    private readonly NumericUpDown _portBox = new();
    private readonly CheckBox _allowControlBox = new();
    private readonly Button _savePasswordButton = new();
    private readonly Button _startButton = new();
    private readonly Button _stopButton = new();
    private readonly Button _disconnectButton = new();
    private readonly Button _openPageButton = new();
    private readonly Button _publicAccessButton = new();
    private readonly Button _copyPublicUrlButton = new();
    private readonly PictureBox _cameraPreview = new();
    private readonly Panel _cameraBanner = new();

    public MainForm()
    {
        _config = ConfigStore.Load();
        _state.Port = _config.Port is > 0 and < 65536 ? _config.Port : 17890;
        _state.PasswordHash = _config.PasswordHash;
        _state.PasswordSalt = _config.PasswordSalt;
        _server = new RemoteServer(_state, _screen, _camera, _microphone);

        Text = "远程助手（被控端）";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(620, 820);
        ClientSize = new Size(640, 880);
        Font = new Font("Microsoft YaHei UI", 10F);
        BackColor = Color.FromArgb(246, 247, 249);
        AutoScroll = true;

        BuildUi();

        _tray = new NotifyIcon
        {
            Text = "远程助手正在运行",
            Icon = SystemIcons.Application,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
        _tray.ContextMenuStrip = BuildTrayMenu();

        _uiTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _uiTimer.Tick += (_, _) => RefreshUi();
        _uiTimer.Start();

        _state.Changed += () =>
        {
            if (IsHandleCreated)
            {
                BeginInvoke(RefreshUi);
            }
        };

        Load += (_, _) => OnLoaded();
        FormClosing += OnFormClosing;
        _passwordBox.PlaceholderText = _state.HasPassword ? "已设置，输入新密码可修改" : "至少 6 位";
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterHotKey(Handle, HotkeyId, ModControl | ModAlt | ModShift, VkEnd);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, HotkeyId);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int wmHotkey = 0x0312;
        if (m.Msg == wmHotkey && m.WParam.ToInt32() == HotkeyId)
        {
            EmergencyDisconnect();
        }

        base.WndProc(ref m);
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            Padding = new Padding(18)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = new Label
        {
            Text = "远程助手",
            Font = new Font("Microsoft YaHei UI", 18F, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6)
        };

        _hintLabel.Text = "仅可在你有权使用、且电脑前的人知情同意的设备上运行。打开摄像头时会同时打开麦克风。本窗口会保持可见，可随时断开远程连接。";
        _hintLabel.AutoSize = true;
        _hintLabel.MaximumSize = new Size(570, 0);
        _hintLabel.ForeColor = Color.FromArgb(70, 78, 90);
        _hintLabel.Margin = new Padding(0, 0, 0, 12);

        _cameraBanner.Height = 42;
        _cameraBanner.Dock = DockStyle.Top;
        _cameraBanner.BackColor = Color.FromArgb(180, 35, 35);
        _cameraBanner.Visible = false;
        _cameraBanner.Padding = new Padding(10, 8, 10, 8);
        _bannerText.Text = "摄像头和麦克风已开启：远程端正在查看画面并收听声音";
        _bannerText.ForeColor = Color.White;
        _bannerText.Dock = DockStyle.Fill;
        _bannerText.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
        _bannerText.TextAlign = ContentAlignment.MiddleLeft;
        _cameraBanner.Controls.Add(_bannerText);

        var infoPanel = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 1,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 0, 0, 10)
        };
        _statusLabel.AutoSize = true;
        _addressLabel.AutoSize = true;
        _addressLabel.MaximumSize = new Size(590, 0);
        _publicUrlLabel.AutoSize = true;
        _publicUrlLabel.MaximumSize = new Size(590, 0);
        _publicUrlLabel.ForeColor = Color.FromArgb(20, 90, 150);
        _clientLabel.AutoSize = true;
        _cameraStateLabel.AutoSize = true;
        _cameraStateLabel.Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold);
        _micStateLabel.AutoSize = true;
        _micStateLabel.Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold);
        _micLevelBar.Minimum = 0;
        _micLevelBar.Maximum = 100;
        _micLevelBar.Height = 16;
        _micLevelBar.Width = 240;
        _micLevelBar.Style = ProgressBarStyle.Continuous;
        _micLevelBar.Visible = false;
        infoPanel.Controls.Add(_statusLabel);
        infoPanel.Controls.Add(_addressLabel);
        infoPanel.Controls.Add(_publicUrlLabel);
        infoPanel.Controls.Add(_clientLabel);
        infoPanel.Controls.Add(_cameraStateLabel);
        infoPanel.Controls.Add(_micStateLabel);
        infoPanel.Controls.Add(_micLevelBar);

        var settings = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 3,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 0, 0, 10)
        };
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));

        settings.Controls.Add(new Label { Text = "访问密码", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 0, 0) }, 0, 0);
        _passwordBox.UseSystemPasswordChar = true;
        _passwordBox.Dock = DockStyle.Fill;
        _passwordBox.PlaceholderText = _state.HasPassword ? "已设置，输入新密码可修改" : "至少 6 位";
        settings.Controls.Add(_passwordBox, 1, 0);
        _savePasswordButton.Text = "保存密码";
        _savePasswordButton.Dock = DockStyle.Fill;
        _savePasswordButton.Click += (_, _) => SavePassword();
        settings.Controls.Add(_savePasswordButton, 2, 0);

        settings.Controls.Add(new Label { Text = "端口", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 0, 0) }, 0, 1);
        _portBox.Minimum = 1024;
        _portBox.Maximum = 65535;
        _portBox.Value = _state.Port;
        _portBox.Dock = DockStyle.Left;
        _portBox.Width = 120;
        settings.Controls.Add(_portBox, 1, 1);

        _allowControlBox.Text = "允许远程键鼠控制";
        _allowControlBox.Checked = true;
        _allowControlBox.AutoSize = true;
        _allowControlBox.CheckedChanged += (_, _) =>
        {
            _state.AllowControl = _allowControlBox.Checked;
            RefreshUi();
        };
        settings.Controls.Add(_allowControlBox, 1, 2);
        settings.SetColumnSpan(_allowControlBox, 2);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 10)
        };
        _startButton.Text = "启动服务";
        _stopButton.Text = "停止服务";
        _disconnectButton.Text = "立即断开远程连接";
        _openPageButton.Text = "打开本机控制页";
        _publicAccessButton.Text = "开启手机流量访问";
        _copyPublicUrlButton.Text = "复制外网地址";
        var cameraSettingsButton = new Button { Text = "打开相机权限设置" };
        var micSettingsButton = new Button { Text = "打开麦克风权限设置" };
        foreach (var button in new[] { _startButton, _stopButton, _disconnectButton, _openPageButton, _publicAccessButton, _copyPublicUrlButton, cameraSettingsButton, micSettingsButton })
        {
            button.AutoSize = true;
            button.Padding = new Padding(10, 6, 10, 6);
            button.Margin = new Padding(0, 0, 8, 8);
            buttons.Controls.Add(button);
        }

        _startButton.Click += async (_, _) => await StartServerAsync();
        _stopButton.Click += async (_, _) => await StopServerAsync();
        _disconnectButton.Click += (_, _) => EmergencyDisconnect();
        _openPageButton.Click += (_, _) => OpenLocalPage();
        _publicAccessButton.Click += async (_, _) => await TogglePublicAccessAsync();
        _copyPublicUrlButton.Click += (_, _) => CopyPublicUrl();
        cameraSettingsButton.Click += (_, _) => OpenPrivacySettings("ms-settings:privacy-webcam");
        micSettingsButton.Click += (_, _) => OpenPrivacySettings("ms-settings:privacy-microphone");

        _cameraPreview.Dock = DockStyle.Fill;
        _cameraPreview.BorderStyle = BorderStyle.FixedSingle;
        _cameraPreview.SizeMode = PictureBoxSizeMode.Zoom;
        _cameraPreview.BackColor = Color.Black;
        _cameraPreview.MinimumSize = new Size(0, 180);
        _cameraPreview.Margin = new Padding(0, 0, 0, 10);

        var footer = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(570, 0),
            ForeColor = Color.FromArgb(90, 96, 108),
            Text = "关闭本窗口会停止全部远程访问。紧急断开快捷键：Ctrl + Alt + Shift + End。\r\n首次启动时，Windows 可能会询问防火墙、相机和麦克风权限，请仅在你信任的网络中允许。"
        };

        root.Controls.Add(title);
        root.Controls.Add(_hintLabel);
        root.Controls.Add(_cameraBanner);
        root.Controls.Add(infoPanel);
        root.Controls.Add(settings);
        root.Controls.Add(buttons);
        root.Controls.Add(_cameraPreview);
        root.Controls.Add(footer);
        Controls.Add(root);
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开窗口", null, (_, _) => RestoreFromTray());
        menu.Items.Add("立即断开远程连接", null, (_, _) => EmergencyDisconnect());
        menu.Items.Add("退出", null, (_, _) => Close());
        return menu;
    }

    private void OnLoaded()
    {
        if (!_config.AcceptedNotice)
        {
            var result = MessageBox.Show(
                this,
                "本软件用于你本人或已获授权的电脑远程协助，并可在本机明确提示的情况下查看摄像头、收听麦克风。\n\n" +
                "运行期间本程序保持可见，电脑前的人可以随时断开或退出。\n" +
                "请勿用于未经同意的监控或控制他人设备。\n\n是否继续？",
                "使用确认",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (result != DialogResult.Yes)
            {
                Close();
                return;
            }

            _config.AcceptedNotice = true;
            ConfigStore.Save(_config);
        }

        RefreshUi();
    }

    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        _uiTimer.Stop();
        _tray.Visible = false;
        await StopServerAsync();
        _tunnel.Dispose();
        _screen.Dispose();
        _camera.Dispose();
        _microphone.Dispose();
        _tray.Dispose();
    }

    private async Task StartServerAsync()
    {
        if (!_state.HasPassword)
        {
            MessageBox.Show(this, "请先设置并保存访问密码。", "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            _startButton.Enabled = false;
            var port = (int)_portBox.Value;
            _config.Port = port;
            ConfigStore.Save(_config);
            await _server.StartAsync(port);
            RefreshUi();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "启动失败：\n" + ex.Message, "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            RefreshUi();
        }
    }

    private async Task StopServerAsync()
    {
        _tunnel.Stop();
        try
        {
            await _server.StopAsync();
        }
        catch
        {
            // ignored
        }

        RefreshUi();
    }

    private async Task TogglePublicAccessAsync()
    {
        if (!_state.ServerRunning)
        {
            MessageBox.Show(this, "请先启动服务。", "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_tunnel.IsRunning)
        {
            _tunnel.Stop();
            RefreshUi();
            return;
        }

        var confirm = MessageBox.Show(
            this,
            "开启后会生成一个 HTTPS 外网地址，手机用流量也能打开。\n\n" +
            "这个地址知道的人都可以打开登录页，请使用足够强的访问密码，不要发给无关的人。\n" +
            "被控端窗口仍会显示外网访问状态，你可以随时关闭。\n\n是否继续？",
            "开启手机流量访问",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes)
        {
            return;
        }

        try
        {
            _publicAccessButton.Enabled = false;
            _publicUrlLabel.Text = "外网访问：正在连接...";
            var url = await _tunnel.StartAsync(_state.Port);
            try { Clipboard.SetText(url); } catch { /* ignored */ }
            MessageBox.Show(this, "外网地址已生成，并复制到剪贴板：\n\n" + url + "\n\n请用手机浏览器打开这个地址。", "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "开启外网访问失败：\n" + ex.Message, "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            RefreshUi();
        }
    }

    private void CopyPublicUrl()
    {
        if (string.IsNullOrWhiteSpace(_tunnel.PublicUrl))
        {
            MessageBox.Show(this, "当前没有可用的外网地址。", "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            Clipboard.SetText(_tunnel.PublicUrl);
            MessageBox.Show(this, "外网地址已复制。", "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SavePassword()
    {
        var password = _passwordBox.Text.Trim();
        if (password.Length < 6)
        {
            MessageBox.Show(this, "密码至少 6 位。", "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var (hash, salt) = PasswordHasher.HashPassword(password);
        _config.PasswordHash = hash;
        _config.PasswordSalt = salt;
        _state.PasswordHash = hash;
        _state.PasswordSalt = salt;
        ConfigStore.Save(_config);
        _passwordBox.Clear();
        _passwordBox.PlaceholderText = "已设置，输入新密码可修改";
        MessageBox.Show(this, "密码已保存。", "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
        RefreshUi();
    }

    private void EmergencyDisconnect()
    {
        _server.StopMonitorDevices();
        _state.DisconnectAll();
        RestoreFromTray();
        RefreshUi();
        _tray.ShowBalloonTip(2500, "远程助手", "已断开全部远程连接，并关闭摄像头和麦克风。", ToolTipIcon.Warning);
    }

    private void OpenPrivacySettings(string uri)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenLocalPage()
    {
        if (!_state.ServerRunning)
        {
            MessageBox.Show(this, "请先启动服务。", "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = $"http://127.0.0.1:{_state.Port}",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "远程助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void RefreshUi()
    {
        if (IsDisposed)
        {
            return;
        }

        var running = _state.ServerRunning;
        _statusLabel.Text = running ? "状态：服务运行中" : "状态：服务未启动";
        _statusLabel.ForeColor = running ? Color.FromArgb(20, 120, 60) : Color.FromArgb(120, 70, 20);

        if (running)
        {
            var addresses = string.Join("\r\n", RemoteServer.GetListenAddresses(_state.Port));
            _addressLabel.Text = "局域网地址：\r\n" + addresses;
        }
        else
        {
            _addressLabel.Text = "启动服务后，同一 Wi-Fi 下可用局域网地址访问。";
        }

        if (_tunnel.IsRunning && !string.IsNullOrWhiteSpace(_tunnel.PublicUrl))
        {
            _publicUrlLabel.Text = "手机流量地址：\r\n" + _tunnel.PublicUrl;
        }
        else if (running)
        {
            _publicUrlLabel.Text = "手机流量访问：未开启。点“开启手机流量访问”后，把生成的 HTTPS 地址发到手机打开。";
        }
        else
        {
            _publicUrlLabel.Text = "手机流量访问：需先启动服务。";
        }

        var remoteActive = _state.ScreenViewers > 0 || _state.ControlClients > 0 || _state.CameraViewers > 0 || _state.AudioListeners > 0;
        _clientLabel.Text = remoteActive
            ? $"远程连接：屏幕 {_state.ScreenViewers}，键鼠 {_state.ControlClients}，摄像头画面 {_state.CameraViewers}，声音 {_state.AudioListeners}"
            : "远程连接：当前无人连接";

        var cameraOn = _camera.IsActive;
        var micOn = _microphone.IsActive;
        _cameraBanner.Visible = cameraOn || micOn;
        _bannerText.Text = micOn
            ? "摄像头和麦克风已开启：远程端正在查看画面并收听声音"
            : "摄像头已开启：麦克风未能打开，远程端目前只能看到画面";
        _cameraStateLabel.Text = cameraOn ? "摄像头：已开启" : "摄像头：关闭";
        _cameraStateLabel.ForeColor = cameraOn ? Color.FromArgb(180, 35, 35) : Color.FromArgb(40, 48, 60);
        _micStateLabel.Text = micOn ? "麦克风：已开启" : "麦克风：关闭";
        _micStateLabel.ForeColor = micOn ? Color.FromArgb(180, 35, 35) : Color.FromArgb(40, 48, 60);
        _micLevelBar.Value = micOn ? Math.Clamp(_microphone.PeakLevel, 0, 100) : 0;
        _micLevelBar.Visible = micOn;
        Text = cameraOn || micOn ? "远程助手（摄像头/麦克风已开启）" : "远程助手（被控端）";
        _tray.Text = cameraOn || micOn ? "远程助手：摄像头/麦克风已开启" : "远程助手正在运行";

        if (cameraOn)
        {
            UpdateCameraPreview();
        }
        else if (_cameraPreview.Image is not null)
        {
            var old = _cameraPreview.Image;
            _cameraPreview.Image = null;
            old.Dispose();
        }

        if ((cameraOn || micOn) && (!Visible || WindowState == FormWindowState.Minimized))
        {
            RestoreFromTray();
        }

        _startButton.Enabled = !running;
        _stopButton.Enabled = running;
        _disconnectButton.Enabled = running;
        _openPageButton.Enabled = running;
        _publicAccessButton.Enabled = running;
        _publicAccessButton.Text = _tunnel.IsRunning ? "关闭手机流量访问" : "开启手机流量访问";
        _copyPublicUrlButton.Enabled = _tunnel.IsRunning && !string.IsNullOrWhiteSpace(_tunnel.PublicUrl);
        _portBox.Enabled = !running;
        _allowControlBox.Checked = _state.AllowControl;
    }

    private void UpdateCameraPreview()
    {
        var jpeg = _camera.LatestJpeg;
        if (jpeg is null || jpeg.Length == 0)
        {
            return;
        }

        try
        {
            using var stream = new MemoryStream(jpeg);
            using var image = Image.FromStream(stream);
            var clone = new Bitmap(image);
            var old = _cameraPreview.Image;
            _cameraPreview.Image = clone;
            old?.Dispose();
        }
        catch
        {
            // Preview is best-effort.
        }
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
