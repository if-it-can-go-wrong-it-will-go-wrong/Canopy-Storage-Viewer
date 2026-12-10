using System.Text.Json;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Canopy.Core;

namespace Canopy.App;

internal static class UiLocalization
{
    private static readonly Dictionary<string, string> captions = Load();
    internal static IReadOnlyDictionary<string, string> Captions => captions;
    public static void Apply(string language)
    {
        UiText.SetLanguage(language);
        foreach (var caption in captions) Application.Current.Resources[caption.Key] = UiText.T(caption.Value);
    }
    private static Dictionary<string, string> Load()
    {
        using var stream = typeof(UiLocalization).Assembly.GetManifestResourceStream("Canopy.App.Localization.ui-strings.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}

public partial class MainWindow
{
    private Task languageChangeTask = Task.CompletedTask;
    private async void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        try { await (languageChangeTask = ChangeLanguageAsync(LanguageCombo.SelectedIndex == 1 ? "en" : "uk")); }
        catch (Exception ex) { ShowError(ex); }
    }
    private async Task ChangeLanguageAsync(string language)
    {
        UiLocalization.Apply(language); settings.Language = language;
        RefreshThemeButton();
        // DataGridColumn is outside the WPF resource tree and does not receive dynamic-resource updates.
        void Headers(DataGrid grid, params string[] keys)
        { for (int i = 0; i < keys.Length; i++) grid.Columns[i].Header = UiText.T(UiLocalization.Captions[keys[i]]); }
        Headers(FilesGrid, "UI.066", "UI.067", "UI.068", "UI.069", "UI.070");
        Headers(LargestGrid, "UI.072", "UI.067", "UI.073");
        IssuesGrid.Columns[0].Header = UiText.T("Шлях"); IssuesGrid.Columns[1].Header = UiText.T("Причина");
        RefreshIssuesCaption();
        SaveSettings();
        foreach (var drive in drives) drive.RefreshLanguage();
        Map.RefreshOverlay();
        if (scanning)
        {
            ViewMeta.Text = UiText.T("  •  попередня карта");
            LogicalHint.Text = UiText.T("Швидке читання файлів");
            AllocatedHint.Text = UiText.T("Точний розмір уточнюється окремо");
            RenderVolumeUsage();
            await ShowProgressAsync();
            var click = lastClickedFile; SelectNode(selected); lastClickedFile = click;
        }
        else if (current is null) ShowHome();
        else
        {
            UpdateSummary();
            // Refresh captions and rows using the existing view. No disk read, statistics walk or rasterization.
            syncing = true;
            try
            {
                if (viewIndex is not null)
                {
                    long total = viewIndex.Weight(current);
                    if (FilesGrid.ItemsSource is IEnumerable<FileRow> rows)
                        FilesGrid.ItemsSource = new ObservableCollection<FileRow>(rows.Select(r => new FileRow(r.Node, viewIndex, total)));
                    if (LargestGrid.ItemsSource is IEnumerable<FileRow> largest)
                        LargestGrid.ItemsSource = new ObservableCollection<FileRow>(largest.Select(r => new FileRow(r.Node, viewIndex, total)));
                    if (LegendList.ItemsSource is IEnumerable<LegendRow> legend)
                        LegendList.ItemsSource = legend.Select(t => t with { }).ToList();
                    ViewMeta.Text = "  •  " + Display.Bytes(total) + (viewIndex.Filtered ? UiText.T(" після фільтра") : "");
                    FilterButton.Content = UiText.T(viewIndex.Filtered ? "Фільтри ●" : "Фільтри");
                    EmptyTitle.Text = UiText.T("Немає видимих файлів");
                    if (total == 0) EmptyHint.Text = UiText.T(current.Issue ?? (viewIndex.Filtered ?
                        "За цими фільтрами немає файлів із ненульовим розміром. Скиньте фільтри або змініть умови." :
                        "У цій папці немає прочитаних файлів із ненульовим розміром. Нульові файли та порожні папки доступні в таблиці."));
                }
            }
            finally { syncing = false; }
            SelectNode(selected); SetStatus();
        }
    }
}
