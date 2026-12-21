using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using DrawingIcon = System.Drawing.Icon;

namespace AC_Controller.Prototype;

public partial class MainWindow : Window
{
    private enum Screen { Overview, Schedules, History, Devices, Settings }

    private sealed class ScheduleEntry(string action, string time, string days, int? temperature = null)
    {
        public string Action { get; } = action;
        public string Time { get; } = time;
        public string Days { get; } = days;
        public int? Temperature { get; } = temperature;
        public bool IsEnabled { get; set; } = true;
        public string Description => Temperature.HasValue ? $"Ajustar para {Temperature.Value} °C" : Action;
    }

    private sealed class DeviceEntry(string name, string brand, string address, string mac, bool online)
    {
        public string Name { get; } = name;
        public string Brand { get; } = brand;
        public string Address { get; } = address;
        public string Mac { get; } = mac;
        public bool Online { get; } = online;
    }

    private sealed class HistoryEntry(DateTime at, string title, string detail, string category, bool failed = false)
    {
        public DateTime At { get; } = at;
        public string Title { get; } = title;
        public string Detail { get; } = detail;
        public string Category { get; } = category;
        public bool Failed { get; } = failed;
        public string TimeText => At.ToString("HH:mm");
    }

    private readonly List<ScheduleEntry> _schedules =
    [
        new("Desligar", "22:30", "Todos os dias"),
        new("Ligar", "06:30", "Segunda a sexta"),
        new("Ajustar temperatura", "21:00", "Domingo", 22)
    ];

    private readonly List<DeviceEntry> _devices =
    [
        new("Sala de estar", "Gree", "192.168.1.35", "00:11:22:33:44:55", true),
        new("Quarto", "Gree", "192.168.1.48", "00:11:22:33:44:66", true)
    ];

    private readonly List<HistoryEntry> _history =
    [
        new(DateTime.Now.AddMinutes(-3), "Temperatura ajustada para 23 °C", "Sala de estar · Frio", "Comando"),
        new(DateTime.Now.AddMinutes(-12), "Modo alterado para Frio", "Comando enviado pela janela", "Comando"),
        new(DateTime.Now.AddHours(-1), "Conexão restabelecida", "O aparelho voltou a responder", "Conexão"),
        new(DateTime.Now.AddHours(-2), "Falha de conexão", "O aparelho não respondeu em 5 segundos", "Conexão", true),
        new(DateTime.Now.AddHours(-3), "Aparelho encontrado na rede", "Sala de estar · 192.168.1.35", "Dispositivo")
    ];

    private Screen _screen = Screen.Overview;
    private string _historyFilter = "Todos";
    private DeviceEntry _selectedDevice = null!;
    private int _temperature = 23;
    private string _mode = "Frio";
    private string _fan = "Médio";
    private string _fins = "Oscilação";
    private bool _isOn = true;
    private bool _isConnected = true;
    private bool _isScanning;
    private bool _startWithWindows;
    private bool _notifications = true;
    private bool _autoReconnect = true;
    private bool _darkTheme;
    private bool _allowExit;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private Forms.NotifyIcon? _notifyIcon;

    public MainWindow()
    {
        InitializeComponent();
        _selectedDevice = _devices[0];
        _toastTimer.Tick += (_, _) =>
        {
            ToastPanel.Visibility = Visibility.Collapsed;
            _toastTimer.Stop();
        };

        CreateTrayIcon();
        RenderCurrentScreen();
        UpdateShell();
    }

    private Brush BrushFrom(string key) => (Brush)FindResource(key);

    private void ApplyTheme()
    {
        var palette = _darkTheme
            ? new Dictionary<string, string>
            {
                ["AppBgBrush"] = "#111821", ["SurfaceBrush"] = "#1A2532", ["TextBrush"] = "#ECF2FA",
                ["MutedBrush"] = "#A3B1C2", ["LineBrush"] = "#304052", ["AccentBrush"] = "#6D9BFF",
                ["AccentSoftBrush"] = "#243A5C", ["GreenBrush"] = "#45C987", ["GreenSoftBrush"] = "#1E3D33",
                ["RedBrush"] = "#FF7985", ["RedSoftBrush"] = "#482A32", ["AmberBrush"] = "#FFD276",
                ["AmberSoftBrush"] = "#44391F"
            }
            : new Dictionary<string, string>
            {
                ["AppBgBrush"] = "#F4F7FB", ["SurfaceBrush"] = "#FFFFFF", ["TextBrush"] = "#172A43",
                ["MutedBrush"] = "#718096", ["LineBrush"] = "#E5EAF1", ["AccentBrush"] = "#2868F6",
                ["AccentSoftBrush"] = "#EDF4FF", ["GreenBrush"] = "#198754", ["GreenSoftBrush"] = "#EAF7EF",
                ["RedBrush"] = "#C83D4B", ["RedSoftBrush"] = "#FCEDEF", ["AmberBrush"] = "#986100",
                ["AmberSoftBrush"] = "#FFF5DE"
            };

        foreach (var (key, value) in palette)
            Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)!);
    }

    private TextBlock Text(string value, double size = 14, string colorKey = "TextBrush", FontWeight? weight = null, TextWrapping wrap = TextWrapping.NoWrap)
    {
        return new TextBlock
        {
            Text = value,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = size,
            Foreground = BrushFrom(colorKey),
            FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private StackPanel Column(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private StackPanel Row(params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private Grid Columns(params GridLength[] widths)
    {
        var grid = new Grid();
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return grid;
    }

    private static void Place(Grid grid, UIElement element, int column, int row = 0)
    {
        Grid.SetColumn(element, column);
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    private Border Card(UIElement child, double padding = 24)
    {
        return new Border
        {
            Background = BrushFrom("SurfaceBrush"),
            BorderBrush = BrushFrom("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(padding),
            Child = child
        };
    }

    private Button Button(string caption, Action action, bool primary = false, double fontSize = 14, Thickness? padding = null)
    {
        var button = new Button
        {
            Content = caption,
            Style = (Style)FindResource(primary ? "PrimaryButton" : "SecondaryButton"),
            FontSize = fontSize
        };
        if (padding.HasValue) button.Padding = padding.Value;
        button.Click += (_, _) => action();
        return button;
    }

    private Border Divider(double marginTop = 18, double marginBottom = 18)
    {
        return new Border
        {
            Height = 1,
            Background = BrushFrom("LineBrush"),
            Margin = new Thickness(0, marginTop, 0, marginBottom)
        };
    }

    private StackPanel Labeled(string label, UIElement control)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(label, 11, "MutedBrush", FontWeights.Bold));
        if (control is FrameworkElement frameworkControl)
            frameworkControl.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(control);
        return panel;
    }

    private ComboBox Choice(string selected, IEnumerable<string> values, Action<string> changed)
    {
        var combo = new ComboBox
        {
            MinWidth = 150,
            Height = 40,
            Padding = new Thickness(9, 4, 9, 4),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14,
            Background = BrushFrom("SurfaceBrush"),
            Foreground = BrushFrom("TextBrush"),
            BorderBrush = BrushFrom("LineBrush"),
            BorderThickness = new Thickness(1)
        };
        foreach (var value in values) combo.Items.Add(value);
        combo.SelectedItem = selected;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is string value && value != selected)
                changed(value);
        };
        return combo;
    }

    private void Navigate(Screen screen)
    {
        _screen = screen;
        RenderCurrentScreen();
        UpdateShell();
    }

    private void RenderCurrentScreen()
    {
        ApplyTheme();
        PageHost.Content = _screen switch
        {
            Screen.Overview => BuildOverview(),
            Screen.Schedules => BuildSchedules(),
            Screen.History => BuildHistory(),
            Screen.Devices => BuildDevices(),
            Screen.Settings => BuildSettings(),
            _ => BuildOverview()
        };
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        var active = _screen switch
        {
            Screen.Overview => OverviewNav,
            Screen.Schedules => SchedulesNav,
            Screen.History => HistoryNav,
            Screen.Devices => DevicesNav,
            _ => SettingsNav
        };

        foreach (var button in new[] { OverviewNav, SchedulesNav, HistoryNav, DevicesNav, SettingsNav })
        {
            button.Background = ReferenceEquals(button, active) ? BrushFrom("AccentSoftBrush") : Brushes.Transparent;
            button.Foreground = ReferenceEquals(button, active) ? BrushFrom("AccentBrush") : BrushFrom("TextBrush");
        }
    }

    private void UpdateShell()
    {
        PageTitle.Text = _screen switch
        {
            Screen.Overview => "Visão geral",
            Screen.Schedules => "Agendamentos",
            Screen.History => "Histórico",
            Screen.Devices => "Dispositivos",
            _ => "Configurações"
        };
        HeaderSubtitle.Text = $"{_selectedDevice.Name} · { _selectedDevice.Brand } · {_selectedDevice.Address}";
        SidebarDeviceName.Text = _selectedDevice.Name;
        SidebarDeviceDetail.Text = $"{_selectedDevice.Brand} · {_selectedDevice.Address}";
        ConnectionStatusText.Text = _isConnected ? "Conectado" : "Sem conexão";
        ConnectionStatusText.Foreground = BrushFrom(_isConnected ? "GreenBrush" : "RedBrush");
        ConnectionDot.Fill = BrushFrom(_isConnected ? "GreenBrush" : "RedBrush");
        ConnectionBadge.Background = BrushFrom(_isConnected ? "GreenSoftBrush" : "RedSoftBrush");
        if (_notifyIcon is not null)
            _notifyIcon.Text = _isConnected ? $"AC Controller · {_selectedDevice.Name}" : "AC Controller · Sem conexão";
    }

    private UIElement BuildOverview()
    {
        var layout = Columns(new GridLength(1.45, GridUnitType.Star), new GridLength(0.8, GridUnitType.Star));
        layout.VerticalAlignment = VerticalAlignment.Top;
        layout.ColumnDefinitions[1].Width = new GridLength(330);
        layout.ColumnDefinitions[0].MinWidth = 500;

        var thermostat = new StackPanel();
        thermostat.Children.Add(Text("Controle do aparelho", 18, "TextBrush", FontWeights.SemiBold));
        thermostat.Children.Add(Text($"{_selectedDevice.Name} · {_selectedDevice.Brand}", 13, "MutedBrush").WithMargin(0, 5, 0, 0));
        thermostat.Children.Add(Divider(19, 20));

        var stateRow = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Place(stateRow, Column(Text("TEMPERATURA DEFINIDA", 11, "MutedBrush", FontWeights.Bold), Text("Ajuste fino de 16 a 30 °C", 12, "MutedBrush").WithMargin(0, 5, 0, 0)), 0);
        Place(stateRow, StatusPill(_isOn ? "Ligado" : "Desligado", _isOn ? "GreenBrush" : "MutedBrush", _isOn ? "GreenSoftBrush" : "AccentSoftBrush"), 1);
        thermostat.Children.Add(stateRow);

        var temperatureRow = Columns(new GridLength(1, GridUnitType.Star), new GridLength(110), new GridLength(1, GridUnitType.Star));
        var minus = Button("−", () => AdjustTemperature(-1), fontSize: 23, padding: new Thickness(8, 3, 8, 3));
        minus.Width = 58; minus.Height = 54; minus.HorizontalAlignment = HorizontalAlignment.Left; minus.IsEnabled = _isConnected && _isOn;
        var temperature = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 22) };
        temperature.Children.Add(Text($"{_temperature}°", 58, "TextBrush", FontWeights.SemiBold));
        temperature.Children.Add(Text("Celsius", 13, "MutedBrush").WithMargin(0, 1, 0, 0));
        var plus = Button("+", () => AdjustTemperature(1), fontSize: 23, padding: new Thickness(8, 3, 8, 3));
        plus.Width = 58; plus.Height = 54; plus.HorizontalAlignment = HorizontalAlignment.Right; plus.IsEnabled = _isConnected && _isOn;
        Place(temperatureRow, minus, 0);
        Place(temperatureRow, temperature, 1);
        Place(temperatureRow, plus, 2);
        temperatureRow.Margin = new Thickness(0, 0, 0, 2);
        thermostat.Children.Add(temperatureRow);
        thermostat.Children.Add(Text(_isOn ? "A temperatura desejada está em destaque para um ajuste rápido." : "Ligue o aparelho para ajustar a temperatura.", 12, "MutedBrush", wrap: TextWrapping.Wrap));
        thermostat.Children.Add(Divider(21, 20));

        var controls = Columns(new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star));
        controls.ColumnDefinitions[0].MinWidth = 145;
        controls.ColumnDefinitions[1].MinWidth = 145;
        controls.ColumnDefinitions[2].MinWidth = 155;
        var mode = Choice(_mode, ["Auto", "Frio", "Desumidificar", "Ventilar", "Quente"], value => ChangeSetting("Modo", value, v => _mode = v));
        var fan = Choice(_fan, ["Baixo", "Médio-baixo", "Médio", "Médio-alto", "Alto", "Forte"], value => ChangeSetting("Ventilação", value, v => _fan = v));
        var fins = Choice(_fins, ["Oscilação", "Direção 1", "Direção 2", "Direção 3", "Direção 4", "Direção 5"], value => ChangeSetting("Aletas", value, v => _fins = v));
        mode.IsEnabled = fan.IsEnabled = fins.IsEnabled = _isConnected && _isOn;
        Place(controls, Labeled("MODO", mode), 0);
        Place(controls, Labeled("VENTILAÇÃO", fan), 1);
        Place(controls, Labeled("ALETAS", fins), 2);
        thermostat.Children.Add(controls);

        var powerButton = Button(_isOn ? "Desligar ar-condicionado" : "Ligar ar-condicionado", TogglePower, primary: true);
        powerButton.Height = 48;
        powerButton.Margin = new Thickness(0, 24, 0, 0);
        powerButton.IsEnabled = _isConnected;
        thermostat.Children.Add(powerButton);

        var leftCard = Card(thermostat, 28);
        leftCard.Margin = new Thickness(0, 0, 22, 0);
        Place(layout, leftCard, 0);

        var right = new StackPanel();
        var next = _schedules.FirstOrDefault(s => s.IsEnabled);
        var scheduleContent = Column(
            Text("PRÓXIMO AGENDAMENTO", 10, "MutedBrush", FontWeights.Bold),
            Text(next?.Time ?? "Sem horário", 30, "TextBrush", FontWeights.SemiBold).WithMargin(0, 12, 0, 0),
            Text(next is null ? "Adicione uma rotina" : $"Hoje · {next.Description}", 14, "MutedBrush").WithMargin(0, 2, 0, 0),
            Button("Ver agendamentos", () => Navigate(Screen.Schedules), fontSize: 13, padding: new Thickness(0, 8, 0, 4)).WithMargin(0, 15, 0, 0));
        var nextCard = Card(scheduleContent, 22);
        nextCard.Margin = new Thickness(0, 0, 0, 18);
        right.Children.Add(nextCard);

        var recent = new StackPanel();
        var heading = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Place(heading, Text("Atividade recente", 16, "TextBrush", FontWeights.SemiBold), 0);
        Place(heading, Button("Ver tudo", () => Navigate(Screen.History), fontSize: 12, padding: new Thickness(5, 5, 0, 5)), 1);
        recent.Children.Add(heading);
        recent.Children.Add(Divider(12, 4));
        foreach (var entry in _history.Take(3))
        {
            recent.Children.Add(HistoryRow(entry, compact: true));
            if (!ReferenceEquals(entry, _history.Take(3).Last())) recent.Children.Add(Divider(9, 9));
        }
        right.Children.Add(Card(recent, 20));
        Place(layout, right, 1);

        return layout;
    }

    private Border StatusPill(string text, string foregroundKey, string backgroundKey)
    {
        return new Border
        {
            Background = BrushFrom(backgroundKey),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 6, 10, 6),
            Child = Text(text, 12, foregroundKey, FontWeights.SemiBold)
        };
    }

    private UIElement BuildSchedules()
    {
        var page = new StackPanel();
        var top = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Place(top, Column(
            Text("Deixe a rotina no horário certo", 15, "MutedBrush"),
            Text($"{_schedules.Count(s => s.IsEnabled)} agendamentos ativos", 12, "MutedBrush").WithMargin(0, 5, 0, 0)), 0);
        Place(top, Button("+ Novo agendamento", AddSchedule, primary: true), 1);
        page.Children.Add(top);

        var rows = new StackPanel();
        rows.Margin = new Thickness(0, 18, 0, 0);
        foreach (var schedule in _schedules)
        {
            var row = Columns(new GridLength(88), new GridLength(1.2, GridUnitType.Star), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto);
            row.Margin = new Thickness(0, 0, 0, 2);
            var timeText = Text(schedule.Time, 20, "TextBrush", FontWeights.SemiBold);
            Place(row, timeText, 0);
            Place(row, Column(Text(schedule.Description, 14, "TextBrush", FontWeights.SemiBold), Text(schedule.Days, 12, "MutedBrush").WithMargin(0, 4, 0, 0)), 1);
            var nextText = Text(schedule.IsEnabled ? "Próxima execução · hoje" : "Pausado", 12, "MutedBrush");
            Place(row, nextText, 2);
            var active = new CheckBox { IsChecked = schedule.IsEnabled, Style = (Style)FindResource("SwitchStyle"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 16, 0) };
            active.Checked += (_, _) => SetScheduleEnabled(schedule, true);
            active.Unchecked += (_, _) => SetScheduleEnabled(schedule, false);
            Place(row, active, 3);
            Place(row, Button("Remover", () => RemoveSchedule(schedule), fontSize: 12, padding: new Thickness(9, 7, 9, 7)), 4);
            rows.Children.Add(new Border { BorderBrush = BrushFrom("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(2, 17, 2, 17), Child = row });
        }

        page.Children.Add(Card(rows, 22).WithMargin(0, 18, 0, 0));
        page.Children.Add(Text("Cada agendamento pode ligar, desligar ou definir a temperatura entre 16 e 30 °C.", 12, "MutedBrush", wrap: TextWrapping.Wrap).WithMargin(3, 13, 0, 0));
        return page;
    }

    private UIElement BuildHistory()
    {
        var page = new StackPanel();
        var tabs = Row(
            FilterButton("Todos"),
            FilterButton("Comandos"),
            FilterButton("Conexão"),
            FilterButton("Dispositivos"));
        page.Children.Add(tabs);

        var filtered = _history.Where(entry => _historyFilter switch
        {
            "Comandos" => entry.Category == "Comando",
            "Conexão" => entry.Category == "Conexão",
            "Dispositivos" => entry.Category == "Dispositivo",
            _ => true
        }).ToList();

        var list = new StackPanel();
        if (filtered.Count == 0)
        {
            list.Children.Add(Text("Nenhuma atividade nesta categoria.", 14, "MutedBrush").WithMargin(0, 14, 0, 14));
        }
        else
        {
            foreach (var entry in filtered)
            {
                list.Children.Add(HistoryRow(entry));
                if (!ReferenceEquals(entry, filtered.Last())) list.Children.Add(Divider(12, 12));
            }
        }
        page.Children.Add(Card(list, 24).WithMargin(0, 16, 0, 0));
        page.Children.Add(Text("O histórico desta prévia é local e usa dados de demonstração.", 12, "MutedBrush").WithMargin(3, 13, 0, 0));
        return page;
    }

    private Button FilterButton(string filter)
    {
        var button = Button(filter, () => { _historyFilter = filter; RenderCurrentScreen(); }, fontSize: 13, padding: new Thickness(13, 8, 13, 8));
        button.Margin = new Thickness(0, 0, 8, 0);
        if (_historyFilter == filter)
        {
            button.Background = BrushFrom("AccentSoftBrush");
            button.Foreground = BrushFrom("AccentBrush");
            button.BorderBrush = BrushFrom("AccentSoftBrush");
        }
        return button;
    }

    private UIElement HistoryRow(HistoryEntry entry, bool compact = false)
    {
        var row = Columns(new GridLength(18), new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = BrushFrom(entry.Failed ? "RedBrush" : entry.Category == "Conexão" ? "GreenBrush" : "AccentBrush"),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 0, 0)
        };
        Place(row, dot, 0);
        var details = Column(Text(entry.Title, compact ? 12 : 14, "TextBrush", FontWeights.SemiBold, TextWrapping.Wrap));
        if (!compact) details.Children.Add(Text(entry.Detail, 12, "MutedBrush", wrap: TextWrapping.Wrap).WithMargin(0, 4, 0, 0));
        Place(row, details, 1);
        Place(row, Text(compact ? "recente" : entry.TimeText, 11, "MutedBrush"), 2);
        return row;
    }

    private UIElement BuildDevices()
    {
        var page = new StackPanel();
        var top = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto);
        Place(top, Column(
            Text("Aparelhos encontrados na rede local", 15, "MutedBrush"),
            Text("A descoberta usa broadcast IPv4 na rede atual.", 12, "MutedBrush").WithMargin(0, 5, 0, 0)), 0);
        var scan = Button(_isScanning ? "Buscando…" : "Buscar na rede", ScanForDevices, primary: true);
        scan.IsEnabled = !_isScanning;
        scan.Margin = new Thickness(0, 0, 9, 0);
        Place(top, scan, 1);
        Place(top, Button(_isConnected ? "Simular falha" : "Reconectar", ToggleConnectionSimulation), 2);
        page.Children.Add(top);

        var current = Column(
            Text("APARELHO SELECIONADO", 10, "MutedBrush", FontWeights.Bold),
            Text(_selectedDevice.Name, 20, "TextBrush", FontWeights.SemiBold).WithMargin(0, 7, 0, 0),
            Text($"{_selectedDevice.Brand} · {_selectedDevice.Address} · MAC {_selectedDevice.Mac}", 13, "MutedBrush").WithMargin(0, 4, 0, 0));
        var currentRow = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Place(currentRow, current, 0);
        Place(currentRow, StatusPill(_isConnected ? "Conectado" : "Sem conexão", _isConnected ? "GreenBrush" : "RedBrush", _isConnected ? "GreenSoftBrush" : "RedSoftBrush"), 1);
        page.Children.Add(Card(currentRow, 22).WithMargin(0, 20, 0, 18));

        var deviceRows = new StackPanel();
        foreach (var device in _devices)
        {
            var row = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto);
            var name = Column(Text(device.Name, 15, "TextBrush", FontWeights.SemiBold), Text($"{device.Brand} · {device.Address} · MAC {device.Mac}", 12, "MutedBrush").WithMargin(0, 5, 0, 0));
            Place(row, name, 0);
            Place(row, StatusPill(device.Online ? "Disponível" : "Offline", device.Online ? "GreenBrush" : "RedBrush", device.Online ? "GreenSoftBrush" : "RedSoftBrush"), 1);
            var choose = Button(ReferenceEquals(device, _selectedDevice) ? "Selecionado" : "Controlar", () => SelectDevice(device), fontSize: 12, padding: new Thickness(12, 8, 12, 8));
            choose.Margin = new Thickness(12, 0, 0, 0);
            choose.IsEnabled = device.Online;
            Place(row, choose, 2);
            deviceRows.Children.Add(new Border { BorderBrush = BrushFrom("LineBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(2, 16, 2, 16), Child = row });
        }
        page.Children.Add(Card(deviceRows, 22));
        page.Children.Add(Text("Os nomes e endereços nesta prévia são fictícios; nenhum pacote é enviado ao aparelho.", 12, "MutedBrush", wrap: TextWrapping.Wrap).WithMargin(3, 13, 0, 0));
        return page;
    }

    private UIElement BuildSettings()
    {
        var page = new StackPanel();
        page.Children.Add(Text("Preferências para o uso diário", 15, "MutedBrush"));

        var connection = Column(
            Text("Conexão local", 16, "TextBrush", FontWeights.SemiBold),
            Text("O protocolo Gree/EWPE Smart usa UDP na rede local.", 12, "MutedBrush").WithMargin(0, 4, 0, 0),
            Divider(16, 5),
            SettingsValueRow("Porta UDP", "7000", "Protocolo local do aparelho"),
            SettingsValueRow("Intervalo de leitura", "3 segundos", "Atualização de status"),
            SwitchRow("Reconexão automática", "Tenta novamente com intervalos crescentes.", _autoReconnect, value => { _autoReconnect = value; ShowToast(value ? "Reconexão automática ativada" : "Reconexão automática pausada"); }));
        page.Children.Add(Card(connection, 22));

        var startup = Column(
            Text("Inicialização e notificações", 16, "TextBrush", FontWeights.SemiBold),
            Text("Escolha como o AC Controller se comporta no Windows.", 12, "MutedBrush").WithMargin(0, 4, 0, 0),
            Divider(16, 5),
            SwitchRow("Iniciar com o Windows", "Abrir a partir da área de notificação ao entrar.", _startWithWindows, value => { _startWithWindows = value; ShowToast("Preferência de inicialização atualizada"); }),
            SwitchRow("Notificações", "Confirmar comandos e avisar sobre falhas.", _notifications, value => { _notifications = value; ShowToast(value ? "Notificações ativadas" : "Notificações desativadas"); }));
        page.Children.Add(Card(startup, 22).WithMargin(0, 16, 0, 0));

        var appearance = Column(
            Text("Aparência", 16, "TextBrush", FontWeights.SemiBold),
            Text("A prévia acompanha a aparência escolhida.", 12, "MutedBrush").WithMargin(0, 4, 0, 0),
            Divider(16, 12));
        var appearanceRow = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Place(appearanceRow, Column(Text("Tema", 14, "TextBrush", FontWeights.SemiBold), Text("Claro ou escuro", 12, "MutedBrush").WithMargin(0, 4, 0, 0)), 0);
        var themeChoice = Choice(_darkTheme ? "Escuro" : "Claro", ["Claro", "Escuro"], value =>
        {
            _darkTheme = value == "Escuro";
            RenderCurrentScreen();
            UpdateShell();
            ShowToast($"Tema {value.ToLowerInvariant()} aplicado");
        });
        themeChoice.MinWidth = 170;
        Place(appearanceRow, themeChoice, 1);
        appearance.Children.Add(appearanceRow);
        page.Children.Add(Card(appearance, 22).WithMargin(0, 16, 0, 0));
        page.Children.Add(Text("As preferências são de demonstração e não são gravadas no arquivo de configuração do aplicativo.", 12, "MutedBrush", wrap: TextWrapping.Wrap).WithMargin(3, 13, 0, 0));
        return page;
    }

    private UIElement SettingsValueRow(string name, string value, string detail)
    {
        var grid = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Place(grid, Column(Text(name, 14, "TextBrush", FontWeights.SemiBold), Text(detail, 12, "MutedBrush").WithMargin(0, 4, 0, 0)), 0);
        Place(grid, Text(value, 14, "TextBrush", FontWeights.SemiBold), 1);
        return new Border { Padding = new Thickness(0, 10, 0, 10), Child = grid };
    }

    private UIElement SwitchRow(string name, string detail, bool enabled, Action<bool> changed)
    {
        var grid = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Place(grid, Column(Text(name, 14, "TextBrush", FontWeights.SemiBold), Text(detail, 12, "MutedBrush", wrap: TextWrapping.Wrap).WithMargin(0, 4, 12, 0)), 0);
        var toggle = new CheckBox { IsChecked = enabled, Style = (Style)FindResource("SwitchStyle"), VerticalAlignment = VerticalAlignment.Center };
        toggle.Checked += (_, _) => changed(true);
        toggle.Unchecked += (_, _) => changed(false);
        Place(grid, toggle, 1);
        return new Border { Padding = new Thickness(0, 11, 0, 11), Child = grid };
    }

    private void AddSchedule()
    {
        var result = ShowScheduleDialog();
        if (result is null) return;
        _schedules.Add(result);
        AddHistory($"Agendamento criado · {result.Description}", $"{result.Time} · {result.Days}", "Comando");
        RenderCurrentScreen();
        ShowToast("Agendamento criado");
    }

    private ScheduleEntry? ShowScheduleDialog()
    {
        var dialog = new Window
        {
            Title = "Novo agendamento",
            Owner = this,
            Width = 500,
            Height = 590,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = BrushFrom("AppBgBrush"),
            FontFamily = new FontFamily("Segoe UI")
        };
        foreach (var key in new[] { "SurfaceBrush", "TextBrush", "MutedBrush", "LineBrush", "AccentBrush", "AccentSoftBrush", "GreenBrush", "GreenSoftBrush", "RedBrush", "RedSoftBrush", "AmberBrush", "AmberSoftBrush", "PrimaryButton", "SecondaryButton" })
            dialog.Resources[key] = FindResource(key);

        var content = new StackPanel { Margin = new Thickness(28) };
        content.Children.Add(Text("Novo agendamento", 22, "TextBrush", FontWeights.Bold));
        content.Children.Add(Text("Defina quando o aparelho deve agir.", 13, "MutedBrush").WithMargin(0, 5, 0, 22));

        var actionChoice = new ComboBox { Height = 40, Padding = new Thickness(9, 4, 9, 4), FontSize = 14, Background = BrushFrom("SurfaceBrush"), Foreground = BrushFrom("TextBrush"), BorderBrush = BrushFrom("LineBrush") };
        foreach (var action in new[] { "Ligar", "Desligar", "Alterar temperatura" }) actionChoice.Items.Add(action);
        actionChoice.SelectedIndex = 0;
        content.Children.Add(Labeled("AÇÃO", actionChoice).WithMargin(0, 0, 0, 16));

        var timeEntry = new TextBox { Text = "22:30", Height = 40, Padding = new Thickness(10, 8, 10, 8), FontSize = 14, Background = BrushFrom("SurfaceBrush"), Foreground = BrushFrom("TextBrush"), BorderBrush = BrushFrom("LineBrush"), BorderThickness = new Thickness(1) };
        content.Children.Add(Labeled("HORÁRIO", timeEntry).WithMargin(0, 0, 0, 16));

        var repeatChoice = new ComboBox { Height = 40, Padding = new Thickness(9, 4, 9, 4), FontSize = 14, Background = BrushFrom("SurfaceBrush"), Foreground = BrushFrom("TextBrush"), BorderBrush = BrushFrom("LineBrush") };
        foreach (var days in new[] { "Todos os dias", "Segunda a sexta", "Fim de semana", "Uma vez" }) repeatChoice.Items.Add(days);
        repeatChoice.SelectedIndex = 0;
        content.Children.Add(Labeled("REPETIR", repeatChoice).WithMargin(0, 0, 0, 16));

        var tempEntry = new TextBox { Text = "22", Height = 40, Padding = new Thickness(10, 8, 10, 8), FontSize = 14, Background = BrushFrom("SurfaceBrush"), Foreground = BrushFrom("TextBrush"), BorderBrush = BrushFrom("LineBrush"), BorderThickness = new Thickness(1), IsEnabled = false };
        var tempGroup = Labeled("TEMPERATURA (16–30 °C)", tempEntry);
        tempGroup.Margin = new Thickness(0, 0, 0, 18);
        tempGroup.Visibility = Visibility.Collapsed;
        content.Children.Add(tempGroup);
        void UpdateTemperatureField()
        {
            var isTemperatureAction = string.Equals(actionChoice.SelectedItem?.ToString(), "Alterar temperatura", StringComparison.Ordinal);
            tempEntry.IsEnabled = isTemperatureAction;
            tempGroup.Visibility = isTemperatureAction ? Visibility.Visible : Visibility.Collapsed;
        }
        actionChoice.SelectionChanged += (_, _) => UpdateTemperatureField();
        actionChoice.DropDownClosed += (_, _) => UpdateTemperatureField();

        var buttons = Row(
            Button("Cancelar", () => { dialog.DialogResult = false; dialog.Close(); }).WithMargin(0, 0, 9, 0),
            Button("Salvar agendamento", () =>
            {
                if (!Regex.IsMatch(timeEntry.Text.Trim(), "^(?:[01]?[0-9]|2[0-3]):[0-5][0-9]$"))
                {
                    MessageBox.Show(dialog, "Use um horário válido, como 22:30.", "Horário inválido", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                int? temperature = null;
                if (string.Equals(actionChoice.SelectedItem?.ToString(), "Alterar temperatura", StringComparison.Ordinal))
                {
                    if (!int.TryParse(tempEntry.Text, out var parsed) || parsed is < 16 or > 30)
                    {
                        MessageBox.Show(dialog, "A temperatura deve ficar entre 16 e 30 °C.", "Temperatura inválida", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                    temperature = parsed;
                }

                var action = actionChoice.SelectedItem?.ToString() ?? "Ligar";
                if (action == "Alterar temperatura") action = "Ajustar temperatura";
                dialog.Tag = new ScheduleEntry(action, timeEntry.Text.Trim(), repeatChoice.SelectedItem as string ?? "Todos os dias", temperature);
                dialog.DialogResult = true;
                dialog.Close();
            }, primary: true));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        content.Children.Add(buttons);

        dialog.Content = content;
        return dialog.ShowDialog() == true ? dialog.Tag as ScheduleEntry : null;
    }

    private void SetScheduleEnabled(ScheduleEntry schedule, bool enabled)
    {
        if (schedule.IsEnabled == enabled) return;
        schedule.IsEnabled = enabled;
        AddHistory($"Agendamento {(enabled ? "ativado" : "pausado")}", $"{schedule.Time} · {schedule.Description}", "Comando");
        RenderCurrentScreen();
        ShowToast(enabled ? "Agendamento ativado" : "Agendamento pausado");
    }

    private void RemoveSchedule(ScheduleEntry schedule)
    {
        _schedules.Remove(schedule);
        AddHistory("Agendamento removido", $"{schedule.Time} · {schedule.Description}", "Comando");
        RenderCurrentScreen();
        ShowToast("Agendamento removido");
    }

    private async void ScanForDevices()
    {
        if (_isScanning) return;
        _isScanning = true;
        RenderCurrentScreen();
        await Task.Delay(850);
        if (_devices.All(device => device.Address != "192.168.1.57"))
            _devices.Add(new DeviceEntry("Escritório", "Gree compatível", "192.168.1.57", "00:11:22:33:44:77", true));
        _isScanning = false;
        AddHistory("Busca na rede concluída", $"{_devices.Count} aparelhos compatíveis encontrados", "Dispositivo");
        RenderCurrentScreen();
        ShowToast("Busca concluída · aparelho encontrado");
    }

    private void SelectDevice(DeviceEntry device)
    {
        if (!device.Online) return;
        _selectedDevice = device;
        _isConnected = true;
        AddHistory("Aparelho selecionado", $"{device.Name} · {device.Address}", "Dispositivo");
        RenderCurrentScreen();
        UpdateShell();
        ShowToast($"{device.Name} selecionado");
    }

    private void ToggleConnectionSimulation()
    {
        _isConnected = !_isConnected;
        if (_isConnected)
        {
            AddHistory("Conexão restabelecida", $"{_selectedDevice.Name} · {_selectedDevice.Address}", "Conexão");
            ShowToast("Conectado novamente");
        }
        else
        {
            AddHistory("Falha de conexão", "O aparelho não respondeu. Verifique a rede local.", "Conexão", true);
            ShowToast("Conexão perdida · confira a rede local", true);
        }
        RenderCurrentScreen();
        UpdateShell();
    }

    private void TogglePower()
    {
        if (!_isConnected) return;
        _isOn = !_isOn;
        AddHistory(_isOn ? "Ar-condicionado ligado" : "Ar-condicionado desligado", _selectedDevice.Name, "Comando");
        RefreshVisibleScreen();
        ShowToast(_isOn ? "Ar-condicionado ligado" : "Ar-condicionado desligado");
    }

    private void AdjustTemperature(int delta)
    {
        if (!_isConnected || !_isOn) return;
        var updated = Math.Clamp(_temperature + delta, 16, 30);
        if (updated == _temperature)
        {
            ShowToast("A faixa permitida é de 16 a 30 °C");
            return;
        }
        _temperature = updated;
        AddHistory($"Temperatura ajustada para {_temperature} °C", _mode, "Comando");
        RefreshVisibleScreen();
        ShowToast($"Temperatura ajustada para {_temperature} °C");
    }

    private void ChangeSetting(string label, string value, Action<string> apply)
    {
        if (!_isConnected || !_isOn) return;
        apply(value);
        AddHistory($"{label} alterada", value, "Comando");
        ShowToast($"{label}: {value}");
    }

    private void RefreshVisibleScreen()
    {
        RenderCurrentScreen();
        UpdateShell();
    }

    private void AddHistory(string title, string detail, string category, bool failed = false)
    {
        _history.Insert(0, new HistoryEntry(DateTime.Now, title, detail, category, failed));
        if (_history.Count > 50) _history.RemoveAt(_history.Count - 1);
    }

    private void ShowToast(string message, bool error = false)
    {
        ToastText.Text = message;
        ToastPanel.Background = BrushFrom(error ? "RedBrush" : "GreenBrush");
        ToastPanel.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void CreateTrayIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Resources", "accontroller.ico");
        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = new DrawingIcon(iconPath),
            Visible = true,
            Text = "AC Controller · Conectado"
        };
        _notifyIcon.DoubleClick += (_, _) => RestoreWindow();
        UpdateTrayMenu();
    }

    private void UpdateTrayMenu()
    {
        if (_notifyIcon is null) return;
        var previous = _notifyIcon.ContextMenuStrip;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(new Forms.ToolStripMenuItem(_isConnected ? $"Conectado · {_selectedDevice.Name}" : "Sem conexão com o aparelho") { Enabled = false });
        menu.Items.Add(new Forms.ToolStripMenuItem(_isOn ? "Desligar ar-condicionado" : "Ligar ar-condicionado", null, (_, _) => TogglePower()) { Enabled = _isConnected });

        var temperature = new Forms.ToolStripMenuItem($"Temperatura · {_temperature} °C") { Enabled = _isConnected && _isOn };
        temperature.DropDownItems.Add("Diminuir 1 °C", null, (_, _) => AdjustTemperature(-1));
        temperature.DropDownItems.Add("Aumentar 1 °C", null, (_, _) => AdjustTemperature(1));
        menu.Items.Add(temperature);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Abrir AC Controller", null, (_, _) => RestoreWindow());
        menu.Items.Add("Sair", null, (_, _) => ExitApplication());
        _notifyIcon.ContextMenuStrip = menu;
        previous?.Dispose();
    }

    private void ShowTrayMenu()
    {
        UpdateTrayMenu();
        _notifyIcon?.ContextMenuStrip?.Show(Forms.Cursor.Position);
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void HideToTray()
    {
        Hide();
        if (_notifications)
            _notifyIcon?.ShowBalloonTip(1800, "AC Controller", "Os controles continuam disponíveis na área de notificação.", Forms.ToolTipIcon.Info);
    }

    private void ExitApplication()
    {
        _allowExit = true;
        _notifyIcon?.Dispose();
        _notifyIcon = null;
        Close();
    }

    private void Overview_Click(object sender, RoutedEventArgs e) => Navigate(Screen.Overview);
    private void Schedules_Click(object sender, RoutedEventArgs e) => Navigate(Screen.Schedules);
    private void History_Click(object sender, RoutedEventArgs e) => Navigate(Screen.History);
    private void Devices_Click(object sender, RoutedEventArgs e) => Navigate(Screen.Devices);
    private void Settings_Click(object sender, RoutedEventArgs e) => Navigate(Screen.Settings);
    private void TrayPreview_Click(object sender, RoutedEventArgs e) => ShowTrayMenu();
    private void HideToTray_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowExit) return;
        e.Cancel = true;
        HideToTray();
    }
}

internal static class UiExtensions
{
    public static T WithMargin<T>(this T element, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        element.Margin = new Thickness(left, top, right, bottom);
        return element;
    }
}
