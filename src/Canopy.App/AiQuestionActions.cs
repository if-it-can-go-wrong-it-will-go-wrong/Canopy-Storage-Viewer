using System.Windows;
using Canopy.Core;

namespace Canopy.App;

public partial class MainWindow
{
    private Action<Uri> openAiChat = BrowserLaunch.OpenChatGpt;
    private static readonly string[] localAiIdentifiers =
    [
        Environment.UserName,
        Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'))
    ];

    private AiFileQuestion? CurrentAiQuestion() => selected is null || selected.IsDeleted ? null :
        AiFileQuestion.Create(selected, UiText.IsEnglish, localAiIdentifiers);

    private void RefreshAiQuestion()
    {
        var question = CurrentAiQuestion();
        // A closed ContextMenu is detached from the resource tree during a language change.
        CopyAiQuestionMenu.Header = UiText.T("Копіювати запит");
        CopyAiQuestionMenu.IsEnabled = question is not null;
        AskAiButton.IsEnabled = question is not null;
        AiDisclosure.Visibility = question is null ? Visibility.Collapsed : Visibility.Visible;
        AiDisclosure.Text = question is null ? "" : UiText.T("Передаємо назву файла/папки та шлях:\n") + question.SanitizedPath;
        AskAiButton.ToolTip = question is null ? UiText.T("Виберіть файл або папку.") :
            UiText.T("Передаємо назву, розширення та шлях із заміною особистих частин. Вміст файла не передається. Правий клік — копіювати запит.") + "\n\n" + question.Prompt;
    }

    private void AskAi_Click(object sender, RoutedEventArgs e)
    {
        // Regenerate at click time: stale selection or a language switch must never reuse a prior request.
        var question = CurrentAiQuestion();
        if (question is null) return;
        try
        {
            openAiChat(question.Url);
            StatusText.Text = UiText.T("Відкрито ChatGPT. Якщо запит не з’явився: правий клік на кнопці → Копіювати запит.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void CopyAiQuestion_Click(object sender, RoutedEventArgs e)
    {
        var question = CurrentAiQuestion();
        if (question is null) return;
        try { Clipboard.SetText(question.Prompt); StatusText.Text = UiText.T("Очищений запит скопійовано."); }
        catch (Exception ex) { ShowError(ex); }
    }
}
