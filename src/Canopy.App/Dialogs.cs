using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Canopy.Core;
using Microsoft.Win32;

namespace Canopy.App;

public class FormWindow : Window
{
    protected readonly StackPanel Form = new() { Margin = new Thickness(24) };
    internal readonly Grid DialogRoot = new();
    internal readonly ScrollViewer FormScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    internal readonly Border FooterBar = new() { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 12) };
    private readonly WrapPanel secondaryActions = new();
    private readonly WrapPanel primaryActions = new() { HorizontalAlignment = HorizontalAlignment.Right };
    protected FormWindow(string title, double width, double height)
    {
        Title = title; MinWidth = 400; MinHeight = 280;
        Width = Math.Min(width, Math.Max(400, SystemParameters.WorkArea.Width - 32));
        Height = Math.Min(height, Math.Max(280, SystemParameters.WorkArea.Height - 48));
        Style = (Style)Application.Current.FindResource(typeof(Window));
        Form.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Text");
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.CanResize;
        DialogRoot.RowDefinitions.Add(new RowDefinition()); DialogRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        DialogRoot.SetResourceReference(Panel.BackgroundProperty, "Bg");
        FormScroll.Content = Form; DialogRoot.Children.Add(FormScroll);
        FooterBar.SetResourceReference(Border.BackgroundProperty, "Panel"); FooterBar.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        var actions = new StackPanel(); actions.Children.Add(secondaryActions); actions.Children.Add(primaryActions); FooterBar.Child = actions;
        Grid.SetRow(FooterBar, 1); DialogRoot.Children.Add(FooterBar); Content = DialogRoot;
        SourceInitialized += (_, _) => MainWindow.UpdateTitleBar(this, ((SolidColorBrush)Application.Current.FindResource("Bg")).Color.R > 128);
    }
    protected void Label(string text, Panel? panel = null) => (panel ?? Form).Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 14, 0, 6), TextWrapping = TextWrapping.Wrap });
    protected TextBox Field(string text = "", Panel? panel = null)
    {
        var box = new TextBox { Text = text }; (panel ?? Form).Children.Add(box); return box;
    }
    protected void Note(string text, Panel? panel = null)
    {
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 8, 0, 0), LineHeight = 18 };
        note.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Muted"); (panel ?? Form).Children.Add(note);
    }
    protected Button Button(string text, Action action, bool primary = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Left, FontSize = 12, Padding = new Thickness(10, 7, 10, 7) };
        button.Click += (_, _) => { try { action(); } catch (Exception ex) { MessageBox.Show(this, UiText.T(ex.Message), Title, MessageBoxButton.OK, MessageBoxImage.Information); } };
        (primary ? primaryActions : secondaryActions).Children.Add(button); return button;
    }
}
internal sealed class ResumeScanWindow : FormWindow
{
    internal bool ContinueScan { get; private set; }

    internal ResumeScanWindow(string path) : base(UiText.T("Продовжити сканування?"), 570, 300)
    {
        Label(path);
        Note(UiText.T("Canopy зберіг прогрес попереднього сканування. Продовжіть із цього місця або почніть заново, щоб перечитати зміни на диску."));
        var resume = Button(UiText.T("Продовжити"), () => { ContinueScan = true; DialogResult = true; }, primary: true);
        resume.IsDefault = true;
        resume.SetResourceReference(StyleProperty, "Primary");
        Button(UiText.T("Почати заново"), () => DialogResult = true, primary: true);
        Button(UiText.T("Скасувати"), () => DialogResult = false, primary: true).IsCancel = true;
    }
}

public sealed class TextWindow : FormWindow
{
    public TextWindow(string title, string text) : base(title, 780, 720)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            BorderThickness = new Thickness(0), Padding = new Thickness(12), FontSize = 13 };
        Form.Children.Add(box); Button(UiText.T("Закрити"), Close, primary: true).IsCancel = true;
    }
}
public sealed class NameWindow : FormWindow
{
    private readonly TextBox name;
    public string Value => name.Text;
    public NameWindow(string current) : base(UiText.T("Перейменувати"), 530, 270)
    {
        Label(UiText.T("Нова назва")); name = Field(current);
        var apply = Button(UiText.T("Перейменувати"), () => DialogResult = true, primary: true); apply.IsDefault = true;
        Button(UiText.T("Скасувати"), () => DialogResult = false, primary: true).IsCancel = true;
        Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
    }
}
public sealed class FilterWindow : FormWindow
{
    private readonly TextBox include, exclude, min, max, from, until;
    private readonly CheckBox hide = new() { Content = UiText.T("Приховати приховані файли й папки"), Margin = new Thickness(0, 18, 0, 0) };
    private string? category;
    private string? extension;
    public FilterSpec Value { get; private set; }
    public FilterWindow(FilterSpec value) : base(UiText.T("Фільтри карти"), 550, 790)
    {
        Value = value; category = value.Category; extension = value.Extension;
        Note(UiText.T("Фільтри змінюють карту й таблиці. Повторне читання диска не потрібне."));
        Label(UiText.T("Включити імена або маски")); include = Field(value.Include);
        Note(UiText.T("Приклад: *.mp4;*.mkv;*.zip. Порожнє поле — усі файли."));
        Label(UiText.T("Виключити імена, маски або папки")); exclude = Field(value.Exclude);
        Note(UiText.T("Приклад: *.tmp;node_modules;*\\cache\\*"));
        Label(UiText.T("Мінімальний розмір")); min = Field(value.MinBytes > 0 ? value.MinBytes.ToString() : "");
        Label(UiText.T("Максимальний розмір")); max = Field(value.MaxBytes?.ToString() ?? "");
        Note(UiText.T("Наприклад: 100 MiB, 2 GiB або точна кількість байтів. 1 GiB = 1 073 741 824 байти."));
        Label(UiText.T("Змінено від (рік-місяць-день)")); from = Field(value.ModifiedAfterUtc?.ToLocalTime().ToString("yyyy-MM-dd") ?? "");
        Label(UiText.T("Змінено до, включно (рік-місяць-день)")); until = Field(value.ModifiedBeforeUtc?.ToLocalTime().AddDays(-1).ToString("yyyy-MM-dd") ?? "");
        hide.IsChecked = value.HideHidden; Form.Children.Add(hide);
        var apply = Button(UiText.T("Застосувати"), () => { Value = Read(); DialogResult = true; }, primary: true); apply.IsDefault = true;
        apply.SetResourceReference(StyleProperty, "Primary");
        Button(UiText.T("Скасувати"), () => DialogResult = false, primary: true).IsCancel = true;
        Button(UiText.T("Скинути всі умови"), () => { Value = new(); DialogResult = true; });
        Button(UiText.T("Зберегти фільтр…"), () =>
        {
            var v = Read();
            var d = new SaveFileDialog { Filter = UiText.T("Фільтр Canopy|*.canopy-filter.json"), FileName = "filter.canopy-filter.json" };
            if (d.ShowDialog(this) == true) File.WriteAllText(d.FileName, JsonSerializer.Serialize(v, new JsonSerializerOptions { WriteIndented = true }));
        });
        Button(UiText.T("Завантажити фільтр…"), () =>
        {
            var d = new OpenFileDialog { Filter = UiText.T("Фільтр Canopy|*.canopy-filter.json") };
            if (d.ShowDialog(this) != true) return;
            var v = JsonSerializer.Deserialize<FilterSpec>(File.ReadAllText(d.FileName)) ?? new();
            include.Text = v.Include; exclude.Text = v.Exclude; min.Text = v.MinBytes.ToString(); max.Text = v.MaxBytes?.ToString() ?? "";
            from.Text = v.ModifiedAfterUtc?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";
            until.Text = v.ModifiedBeforeUtc?.ToLocalTime().AddDays(-1).ToString("yyyy-MM-dd") ?? "";
            hide.IsChecked = v.HideHidden; category = v.Category; extension = v.Extension;
        });
    }
    private FilterSpec Read()
    {
        if (!Display.TryBytes(min.Text, out var lo) || !Display.TryBytes(max.Text, out var hi)) throw new ArgumentException(UiText.T("Некоректний розмір. Приклад: 100 MiB."));
        if (max.Text.Trim().Length > 0 && hi < lo) throw new ArgumentException(UiText.T("Максимальний розмір має бути не меншим за мінімальний."));
        static DateTime? Date(string text)
        {
            if (text.Trim().Length == 0) return null;
            if (!DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new ArgumentException(UiText.T("Введіть дату як 2026-11-08."));
            return DateTime.SpecifyKind(date, DateTimeKind.Local);
        }
        var start = Date(from.Text); var end = Date(until.Text);
        if (start.HasValue && end.HasValue && start > end) throw new ArgumentException(UiText.T("Кінцева дата передує початковій."));
        return new FilterSpec { Include = include.Text.Trim(), Exclude = exclude.Text.Trim(), MinBytes = lo, MaxBytes = max.Text.Trim().Length == 0 ? null : hi,
            ModifiedAfterUtc = start?.ToUniversalTime(), ModifiedBeforeUtc = end?.AddDays(1).ToUniversalTime(), HideHidden = hide.IsChecked == true, Category = category, Extension = extension };
    }
}
public sealed class AppearanceWindow : FormWindow
{
    internal Action ApplySettings { get; }
    internal TabItem DeveloperTab { get; } = new();
    public AppearanceWindow(AppSettings settings) : base(UiText.T("Кольори й вигляд"), 590, 800)
    {
        Label(UiText.T("Відмальовування мапи"));
        var renderer = new ComboBox { Name = "MapRenderer", ItemsSource = new[] { UiText.T("GPU — відеокарта"), UiText.T("CPU — процесор") },
            SelectedIndex = settings.UseGpu ? 0 : 1 };
        System.Windows.Automation.AutomationProperties.SetName(renderer, UiText.T("Відмальовування мапи"));
        Form.Children.Add(renderer);
        Note(UiText.T("Зміна не потребує повторного сканування."));
        var colors = new CheckBox { Content = UiText.T("Кольори за типами файлів"), IsChecked = settings.ColorByType, Margin = new Thickness(0, 10, 0, 0) };
        Form.Children.Add(colors);
        Note(UiText.T("Світла, темна й автоматична тема перемикаються кнопкою у верхній панелі."));
        Note(UiText.T("Файли й підпапки утворюють витягнуті паралельні ряди та успадковують рельєф папки."));
        Label(UiText.T("Порядок прямокутників"));
        var sort = new ComboBox { ItemsSource = new[] { UiText.T("Від найбільших"), UiText.T("Від найменших"), UiText.T("За назвою"), UiText.T("Спочатку нові") }, SelectedIndex = (int)settings.Sort };
        Form.Children.Add(sort);

        // Each page has its own viewport. Apply/Cancel remain in the fixed footer.
        FormScroll.Content = null; DialogRoot.Children.Remove(FormScroll);
        var generalScroll = new ScrollViewer { Content = Form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var tabs = new TabControl { Name = "AppearanceTabs" };
        tabs.Items.Add(new TabItem { Header = UiText.T("Загальні"), Content = generalScroll });
        var developerOptions = new CheckBox { Name = "DeveloperOptions", Content = UiText.T("Опції розробника"),
            IsChecked = settings.DeveloperOptionsEnabled, VerticalAlignment = VerticalAlignment.Center };
        var reset = new Button { Name = "ResetDeveloperSettings", Content = UiText.T("Відновити стандартні параметри"),
            HorizontalAlignment = HorizontalAlignment.Right, FontSize = 11, Padding = new Thickness(9, 6, 9, 6) };
        var header = new DockPanel { Margin = new Thickness(24, 14, 24, 6), LastChildFill = true };
        DockPanel.SetDock(reset, Dock.Right); header.Children.Add(reset); header.Children.Add(developerOptions);
        var developer = new StackPanel { Name = "DeveloperSettings", Margin = new Thickness(24, 0, 24, 24) };
        FormScroll.Content = developer;
        var developerPage = new DockPanel(); DockPanel.SetDock(header, Dock.Top);
        developerPage.Children.Add(header); developerPage.Children.Add(FormScroll);
        DeveloperTab.Header = UiText.T("Для розробника"); DeveloperTab.Content = developerPage;
        tabs.Items.Add(DeveloperTab); tabs.SelectedIndex = 0; DialogRoot.Children.Insert(0, tabs);
        void EnableDeveloperOptions()
        {
            developer.IsEnabled = developerOptions.IsChecked == true;
            reset.IsEnabled = developer.IsEnabled;
        }
        developerOptions.Checked += (_, _) => EnableDeveloperOptions();
        developerOptions.Unchecked += (_, _) => EnableDeveloperOptions();
        EnableDeveloperOptions();

        Label(UiText.T("Загальна яскравість тайлів"), developer);
        var brightness = new Slider { Name = "TileBrightness", Minimum = 25, Maximum = 200, Value = settings.Brightness * 100,
            TickFrequency = 5, IsSnapToTickEnabled = true, SmallChange = 5, LargeChange = 25 };
        System.Windows.Automation.AutomationProperties.SetName(brightness, UiText.T("Загальна яскравість тайлів"));
        var brightnessValue = new TextBlock { Text = brightness.Value.ToString("0") + "%", Width = 48, TextAlignment = TextAlignment.Right };
        var brightnessRow = new DockPanel(); DockPanel.SetDock(brightnessValue, Dock.Right);
        brightnessRow.Children.Add(brightnessValue); brightnessRow.Children.Add(brightness); developer.Children.Add(brightnessRow);
        brightness.ValueChanged += (_, _) => brightnessValue.Text = brightness.Value.ToString("0") + "%";
        Note(UiText.T("100% — стандартна яскравість. Змінює освітленість усієї поверхні тайлів."), developer);
        Label(UiText.T("Висота рельєфу папок (0.05–4)"), developer); var height = Field(settings.CushionHeight.ToString(CultureInfo.InvariantCulture), developer);
        height.Name = "CushionHeight";
        Label(UiText.T("Сила вкладених рівнів (0.1–1)"), developer); var scale = Field(settings.CushionScale.ToString(CultureInfo.InvariantCulture), developer);
        scale.Name = "CushionScale";
        Note(UiText.T("Значення SequoiaView: висота 1, сила вкладених рівнів 0.75. Менша сила підкреслює великі папки."), developer);
        Label(UiText.T("Гама градієнтів"), developer);
        var gamma = new Slider { Name = "GradientGamma", Minimum = .5, Maximum = 3, Value = settings.Gamma,
            TickFrequency = .1, IsSnapToTickEnabled = true, SmallChange = .1, LargeChange = .5 };
        System.Windows.Automation.AutomationProperties.SetName(gamma, UiText.T("Гама градієнтів"));
        var gammaValue = new TextBlock { Text = gamma.Value.ToString("0.0", UiText.Culture), Width = 48, TextAlignment = TextAlignment.Right };
        var gammaRow = new DockPanel(); DockPanel.SetDock(gammaValue, Dock.Right);
        gammaRow.Children.Add(gammaValue); gammaRow.Children.Add(gamma); developer.Children.Add(gammaRow);
        gamma.ValueChanged += (_, _) => gammaValue.Text = gamma.Value.ToString("0.0", UiText.Culture);
        Note(UiText.T("За замовчуванням 2,0. Збільште гаму для ширшого білого відблиску та світліших середніх тонів."), developer);
        Label(UiText.T("Деталі файлів"), developer);
        var shadows = new Slider { Name = "LocalContrast", Minimum = 0, Maximum = 100, Value = settings.LocalContrast * 100,
            TickFrequency = 5, IsSnapToTickEnabled = true, SmallChange = 5, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(shadows, UiText.T("Деталі файлів"));
        var shadowValue = new TextBlock { Text = shadows.Value.ToString("0") + "%", Width = 48, HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right };
        var shadowRow = new DockPanel(); DockPanel.SetDock(shadowValue, Dock.Right);
        shadowRow.Children.Add(shadowValue); shadowRow.Children.Add(shadows); developer.Children.Add(shadowRow);
        shadows.ValueChanged += (_, _) => shadowValue.Text = shadows.Value.ToString("0") + "%";
        Note(UiText.T("50% — класичний рельєф. Менші значення пом’якшують дрібні файли, більші — підкреслюють їх. Спільний градієнт папки зберігається."), developer);
        Label(UiText.T("Кольори категорій"), developer);
        var categories = Field(string.Join("\n", FileKinds.Groups.Select(g => UiText.T(g.Key) + "=" + (settings.CategoryColors.GetValueOrDefault(g.Key) ?? g.Color))), developer);
        categories.Name = "CategoryColors";
        categories.AcceptsReturn = true; categories.Height = 174; categories.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Label(UiText.T("Кольори окремих розширень"), developer); var extensions = Field(string.Join("\n", settings.ExtensionColors.Select(p => p.Key + "=" + p.Value)), developer);
        extensions.Name = "ExtensionColors";
        extensions.AcceptsReturn = true; extensions.Height = 100; extensions.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Note(UiText.T("Один колір на рядок: .mp4=#5E8FFF. Такі кольори мають пріоритет над категоріями."), developer);
        reset.Click += (_, _) =>
        {
            var defaults = new AppSettings();
            brightness.Value = defaults.Brightness * 100; height.Text = defaults.CushionHeight.ToString(CultureInfo.InvariantCulture);
            scale.Text = defaults.CushionScale.ToString(CultureInfo.InvariantCulture);
            gamma.Value = defaults.Gamma; shadows.Value = defaults.LocalContrast * 100;
            categories.Text = string.Join("\n", FileKinds.Groups.Select(g => UiText.T(g.Key) + "=" + g.Color));
            extensions.Clear();
        };
        ApplySettings = () =>
        {
            if (!double.TryParse(height.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var h) || !double.IsFinite(h) || h < .05 || h > 4)
                throw new ArgumentException(UiText.T("Висота має бути від 0.05 до 4."));
            if (!double.TryParse(scale.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || !double.IsFinite(f) || f < .1 || f > 1)
                throw new ArgumentException(UiText.T("Сила вкладених рівнів має бути від 0.1 до 1."));
            var cat = Parse(categories.Text).ToDictionary(p => FileKinds.Groups.FirstOrDefault(g => g.Key == p.Key || UiText.T(g.Key) == p.Key).Key ?? p.Key, p => p.Value);
            var ext = Parse(extensions.Text);
            if (cat.Keys.Any(k => !FileKinds.Groups.Any(g => g.Key == k))) throw new ArgumentException(UiText.T("Невідома назва категорії."));
            if (ext.Keys.Any(k => !k.StartsWith('.') || k.Length < 2 || k.Contains(' '))) throw new ArgumentException(UiText.T("Розширення має починатися з крапки: .mp4"));
            settings.CushionHeight = h; settings.CushionScale = f; settings.ColorByType = colors.IsChecked == true;
            settings.LocalContrast = shadows.Value / 100;
            settings.Gamma = gamma.Value;
            settings.Brightness = brightness.Value / 100; settings.DeveloperOptionsEnabled = developerOptions.IsChecked == true;
            settings.UseGpu = renderer.SelectedIndex == 0;
            settings.RenderingVersion = 5; settings.Sort = (SortMode)Math.Max(0, sort.SelectedIndex); settings.CategoryColors = cat; settings.ExtensionColors = ext;
        };
        var apply = Button(UiText.T("Застосувати"), () => { ApplySettings(); DialogResult = true; }, primary: true);
        apply.IsDefault = true; apply.SetResourceReference(StyleProperty, "Primary");
        Button(UiText.T("Скасувати"), () => DialogResult = false, primary: true).IsCancel = true;
    }
    private static Dictionary<string, string> Parse(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[1].Length != 7 || !parts[1].StartsWith('#')) throw new FormatException(UiText.T("Потрібен формат Назва=#RRGGBB."));
            _ = (Color)ColorConverter.ConvertFromString(parts[1]); values[parts[0]] = parts[1];
        }
        return values;
    }
}
