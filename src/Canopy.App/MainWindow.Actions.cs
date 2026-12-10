using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Canopy.Core;
using Microsoft.Win32;

namespace Canopy.App;

public partial class MainWindow
{
    private bool FileActionsAllowed()
    {
        if (selected is null || selected.IsDeleted || fileOperation || FileActionScan() is not { } scanned) return false;
        if (scanned.FromSnapshot) { ShowError(new InvalidOperationException(UiText.T("Знімок доступний лише для перегляду. Натисніть F5, щоб пересканувати папку."))); return false; }
        return true;
    }
    private void ShowFileMenu(DiskNode node, FrameworkElement target)
    {
        SelectNode(node);
        var menu = new ContextMenu { PlacementTarget = target };
        void Add(string label, RoutedEventHandler handler, bool enabled = true)
        { var item = new MenuItem { Header = label, IsEnabled = enabled }; item.Click += handler; menu.Items.Add(item); }
        bool live = !node.IsDeleted && !fileOperation && FileActionScan() is { FromSnapshot: false };
        Add(UiText.T("Перейти до папки"), async (_, _) => await EnterAsync(node), !node.IsDeleted);
        Add(UiText.T("Відкрити у Windows"), OpenSelected_Click, live);
        Add(UiText.T("Показати у Провіднику"), Reveal_Click, live);
        Add(UiText.T("Копіювати повний шлях"), CopyPath_Click);
        Add(UiText.T("Властивості"), Properties_Click, live);
        Add(UiText.T("Спитай AI про це"), AskAi_Click, !node.IsDeleted);
        menu.Items.Add(new Separator());
        Add(UiText.T("Перейменувати…"), Rename_Click, live && node.Parent is not null);
        Add(UiText.T("Видалити…"), Delete_Click, live && node.Parent is not null);
        menu.IsOpen = true;
    }
    private void OpenSelected_Click(object sender, RoutedEventArgs e)
    {
        if (!FileActionsAllowed()) return;
        try { ShellActions.Open(selected!.FullPath); } catch (Exception ex) { ShowError(ex); }
    }
    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (!FileActionsAllowed()) return;
        try { ShellActions.Reveal(selected!.FullPath); } catch (Exception ex) { ShowError(ex); }
    }
    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (selected is null) return;
        try { Clipboard.SetText(selected.FullPath); StatusText.Text = UiText.T("Шлях скопійовано."); } catch (Exception ex) { ShowError(ex); }
    }
    private void Properties_Click(object sender, RoutedEventArgs e)
    {
        if (!FileActionsAllowed()) return;
        try { ShellActions.Properties(new WindowInteropHelper(this).Handle, selected!.FullPath); } catch (Exception ex) { ShowError(ex); }
    }
    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (!FileActionsAllowed()) return;
        var node = selected!; var scanned = FileActionScan()!;
        try
        {
            SetFileOperation(true);
            var target = await Task.Run(() => MutationTarget.Capture(node, scanned));
            if (closing || !IsCurrentActionScan(scanned)) return;
            var dialog = new NameWindow(node.Name) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            if (!Paths.IsSafeName(dialog.Value) || dialog.Value.EndsWith('.') || dialog.Value.EndsWith(' '))
                throw new ArgumentException(UiText.T("У назві не можна використовувати \\ / : * ? \" < > |, крапку або пробіл у кінці."));
            await RenameAndKeepMapAsync(node, scanned, dialog.Value, target);
        }
        catch (Exception ex) { ShowError(ex); }
        finally { SetFileOperation(false); }
    }
    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (!FileActionsAllowed()) return;
        var node = selected!; var scanned = FileActionScan()!;
        try
        {
            SetFileOperation(true);
            var target = await Task.Run(() => MutationTarget.Capture(node, scanned));
            if (closing || !IsCurrentActionScan(scanned)) return;
            string message = UiText.F("Видалити {0}?\n\n{1}\n\nРозмір файлів: {2}.\n\n", (node.IsDirectory ? UiText.T("папку з усім її вмістом") : UiText.T("файл")), node.FullPath, Display.Bytes(node.LogicalBytes)) +
                UiText.T("Windows спробує перенести об’єкт до Кошика. Якщо накопичувач не підтримує Кошик (наприклад, мережевий), Windows покаже окреме підтвердження остаточного видалення.");
            if (SystemFiles.Warning(node) is { } systemWarning) message = UiText.T(systemWarning) + "\n\n" + message;
            if (MessageBox.Show(this, message, UiText.T("Підтвердження видалення"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await DeleteAndKeepMapAsync(node, scanned, target);
        }
        catch (OperationCanceledException) { StatusText.Text = UiText.T("Видалення скасовано."); }
        catch (Exception ex) { ShowError(ex); }
        finally { SetFileOperation(false); }
    }
    private void SetFileOperation(bool active)
    {
        fileOperation = active;
        ActionPanel.IsEnabled = selected is { IsDeleted: false } && !active && FileActionScan() is not null;
        ScanButton.IsEnabled = !scanning && !active;
        if (active) StatusText.Text = UiText.T("Файлова операція Windows…");
    }
    private void Issues_Click(object sender, RoutedEventArgs e)
    {
        ResultsTabs.SelectedItem = ErrorsTab;
        if (scanning && scanner is { } engine) RefreshIssues(engine.ReadIssues, engine.Progress.Errors);
        else if (result is not null) RefreshIssues(() => result.Issues, result.IssueCount);
    }
    private void Help_Click(object sender, RoutedEventArgs e)
    {
        new TextWindow(UiText.T("Canopy • довідка"), UiText.T("""
Canopy 1.4.24 GPU — аналіз дискового простору

ШВИДКИЙ ПЕРЕГЛЯД
Спочатку програма швидко збирає імена, структуру папок і логічні розміри файлів. Карта стає доступною під час читання. Потім окремий етап уточнює фактично виділені блоки та повторні жорсткі посилання. Поки уточнення триває, замість невідомого розміру показано «…» або «≥», у деталях — «уточнюється…». Якщо точний розмір недоступний і після завершення, це явно зазначено. Файли, які змінилися між етапами, потрапляють у журнал помилок.
Перехід у папку зосереджує обидва етапи на ній; повернення вгору продовжує незавершені роботи. «Зупинити» скасовує обидва етапи без автоматичного перезапуску. Готова логічна карта не перебудовується лише через уточнення розміру на диску. Прискорено саме доступ до карти; повний цикл із точним обліком може тривати довше через додатковий прохід.

Гама градієнтів за замовчуванням становить 2,0. Вища гама розширює білий відблиск і робить середні тони світлішими.

СТАТУС, СПИСКИ Й КОШИК
Індикатор читання розташований над картою й не перекриває її. Коли відкриту папку прочитано і решта диска чекає, анімація вимикається. Повернення вгору продовжує читання. Внизу одночасно видно «Вміст папки» й «Найбільші 100», їхню ширину можна змінювати роздільником. Вкладка «Помилки» показує шляхи й причини помилок навіть під час читання. Зберігаються перші 2000 записів і повний лічильник. Кольори категорій можна налаштувати у вкладці для розробника.
Кошик Windows має нейтральний колір зі звичайним градієнтом кожного файла та спільним рельєфом папок; штрихування накладається поверх градієнта. Файли в ньому залишаються видимими й доступними для вибору: вони вже в кошику, але ще займають місце.

ІНДИКАЦІЯ ЗАПОВНЕННЯ
У полі «Вільно» смужка показує обсяг усього диска. Колірні сегменти відповідають категоріям файлів із відомим виділеним місцем. Нейтральний сегмент показує решту зайнятого простору. Смужки накопичувачів показують загальне зайняте місце: менше 80% — звичайний колір, 80–менше 95% — помаранчевий, від 95% — червоний. У підказці є точний відсоток і пояснення. Це попередження про запас вільного місця, а не діагностика швидкості чи справності диска.

ПОВЕРНЕННЯ ДО РОБОТИ
Після запуску Canopy відкриває останню папку або знімок. Для перерваного сканування може зберегтися локальна контрольна точка. Повернення до того самого диска чи папки в поточному сеансі автоматично продовжує читання. Після перезапуску програма пропонує продовжити або почати заново. Контрольна точка діє 24 години. Прострочені записи очищаються під час запуску й роботи. Явний шлях при запуску має пріоритет.

ДІЇ ПІД ЧАС СКАНУВАННЯ
Для вже прочитаних файлів і папок доступні відкриття у Windows/Провіднику, копіювання шляху, властивості, перейменування й видалення. Під час самої файлової операції інші файлові дії тимчасово блокуються; нові каталоги очікують її завершення. Перейменування й видалення оновлюють поточне дерево без повторного сканування. Видалені об’єкти не повертаються після завершення читання. Знімки залишаються лише для перегляду.

СИСТЕМНІ ФАЙЛИ
Типові кольори системних файлів — червоний, архівів — помаранчевий. Системні файли визначаються стандартними системними розташуваннями (Windows, Boot, Recovery, System Volume Information, службові файли в корені диска) або атрибутом System. Самі розширення .dll/.sys і атрибут ReadOnly не роблять файл системним. Звичайна вкладена папка проєкту з назвою Windows не є системним розташуванням. Системний колір має пріоритет над кольором розширення; його можна змінити в палітрі категорій. У деталях показано причину й попередження. Це ознака ризику, а не повний перелік важливих файлів або гарантія безпечності видалення решти. Колишню категорію «Розробка / 3D» прибрано: текстовий код і налаштування належать до документів, 3D-ресурси — до іншого.

НАВІГАЦІЯ ПІД ЧАС ЧИТАННЯ
Подвійний клік по папці в таблиці або блоку карти відкриває папку й зосереджує читання на ній. Інші гілки чекають. Уже розпочаті запити Windows можуть завершитися; нові каталоги поза відкритою гілкою не починаються. При поверненні вгору черга продовжується. Уже прочитані файли й папки не читаються повторно: їхні дані відразу належать спільній карті диска. «Зупинити» скасовує всю роботу.

КЕШ І НАВАНТАЖЕННЯ
Кеш готових карт і таблиць зберігається лише в поточному сеансі: до чотирьох записів кожного виду, до 64 МіБ для карт і до 16 МіБ для таблиць, із меншими бюджетами на комп’ютерах з меншою пам’яттю. Невикористані понад п’ять хвилин записи очищаються; новий аналіз, Stop і закриття очищають кеш. Окремо на диску можуть зберігатися контрольні точки перерваного сканування. Попередній перегляд спільно використовує дані файлів зі сканером. Для відмальовки зберігаються тільки блоки, які мають пікселі в цьому масштабі; дані всіх прочитаних файлів залишаються в дереві й таблиці. Карта обмежена чотирма мільйонами пікселів. Метадані мають орієнтовний бюджет: 1/8 доступної програмі пам’яті, від 192 МіБ до 1 ГіБ. Це не обмеження всієї пам’яті процесу. При вичерпанні бюджету читання завершується з явно позначеним частковим результатом; відкрийте меншу папку та натисніть «Сканувати».
Автоматичне читання підлаштовується під HDD, SSD, NVMe, USB і мережу. Ручний вибір кількості потоків збережено. Побудова карти використовує до половини логічних процесорів, щонайбільше чотири потоки; проміжні кадри — до двох. Читання й обчислення мають фоновий пріоритет Windows, інтерфейс — звичайний. Це зменшує конкуренцію за ресурси, але не гарантує відсутності затримок на всіх драйверах і накопичувачах.

КАРТА
Площа прямокутника пропорційна вибраному розміру. Кольори позначають типи файлів. Перший клік на карті показує деталі підсвіченої папки поточного рівня; другий і всі наступні кліки всередині цієї групи вибирають файли. Клік по іншій групі спочатку вибирає її папку; наступні кліки в ній знову вибирають файли. Подвійний клік по блоку відкриває лише наступний рівень від поточної карти: диск → SteamLibrary → steamapps, навіть якщо натиснутий файл лежить глибше. Ctrl+подвійний клік відкриває безпосередню батьківську папку файла під курсором. Адреса, карта й таблиця показують вміст цієї папки без нового сканування. Жовтий контур під курсором позначає папку наступного рівня. Два окремі кліки залишають вибір папки, потім файла. Для переходу також доступні Enter і контекстне меню. Подвійний клік по рядку папки відкриває її карту. При наведенні контур підсвічує батьківську папку. Праве натискання відкриває дії.
Кожна папка має спільний рельєф, який успадковують усі її файли й підпапки. Власний вигин файла слабшає з глибиною: дрібні файли утворюють текстуру спільної групи. Паралельні ряди витягнутих прямокутників заповнюють кожну папку. На поточному масштабі щільна група дрібних файлів може мати один блок зі спільним розміром. Відкрийте папку, щоб побачити деталі; нульові файли є в таблиці. У меню «Кольори й вигляд» можна налаштувати рельєф, кольори й порядок. «Деталі файлів»: 50% — природний вигин, менші значення пом’якшують його, більші підсилюють зі збереженням градієнта папки. У вкладці «Для розробника» ввімкніть «Опції розробника», щоб змінити яскравість, висоту рельєфу, силу вкладених рівнів, гаму, деталі файлів і кольори. «Відновити стандартні параметри» скидає ці поля; зміни набувають чинності після «Застосувати». «Застосувати» оновлює карту без повторного сканування.
UA / EN у верхній панелі миттєво перемикає мову без повторного сканування. Вибір зберігається.
Кнопка поруч перемикає світлу, темну й автоматичну тему по колу. Авто стежить за оформленням програм Windows. Світла тема використовує окремі світлі матеріали карти; рельєф і площі файлів збережено. Кнопки дій у діалогах закріплені внизу незалежно від прокручування полів.
«Зупинити» скасовує читання, попередній перегляд і підготовку карти. Після зупинки робота не відновлюється сама; натисніть «Сканувати» або виберіть диск для нового аналізу. Перемикання накопичувача скасовує попередній аналіз, пізні результати старого завдання не застосовуються. Карта показує знайдені вкладені файли ще під час читання, таблиця — уже прочитаний вміст кореневої папки. Нові дані додаються порціями, готові вузли повторно використовуються. Перехід між кадрами — 100 мс; пауза між ними автоматично зростає, якщо підготовка повільна. Сканування не чекає на відмальовку.

РОЗМІРИ ТА ТОЧНІСТЬ
«Розмір файлів» — логічний розмір кожного імені, включно з повторними жорсткими посиланнями.
«Виділено на диску» — виділені блоки, повідомлені файловою системою. Якщо доступні ідентифікатори файлів, повторні жорсткі посилання враховано один раз за першим знайденим іменем. Розподіл блоків між папками з такими посиланнями може змінитися між скануваннями.
Показники Windows «Зайнято» та «Вільно» стосуються цілого тому, навіть якщо сканується лише папка. Системні метадані, тіньові копії, інші потоки даних, недоступні файли, серверна дедуплікація та зміни під час сканування можуть створювати різницю. Розмір файлу не є обіцянкою, скільки звільнить його видалення.
Якщо файловий сервер не надає виділений розмір, невідомі значення не підмінюються логічними: підсумок позначено «≥». Сканування працює з правами поточного користувача. Помилки доступу видно в журналі.

НАКОПИЧУВАЧІ
Підтримуються шляхи Windows: локальні SSD/HDD, підключені USB, букви мережевих дисків і \\server\share. FTP/SFTP та S3 не є файловими шляхами Windows: спочатку підключіть їх як диск.
Символічні посилання та точки монтування не обходяться. Хмарні файли читаються як метадані без відкриття вмісту. Доступність метаданих залежить від провайдера.
Мережеві диски читаються за один прохід. Автоматично працює один читач, вручну доступно до двох. Скасування залежить також від часу відповіді драйвера.

ФІЛЬТРИ
Пошук працює за частиною шляху всередині сканування. Маски включення/виключення: *.mp4;*.zip. Підтримуються мінімальний і максимальний розмір (1 GiB, 200 MiB), діапазон дат і приховані файли. Натискання категорії кольору фільтрує карту. Діапазон дат включає обидва вибрані дні.
Компактний рядок статистики завжди показує все сканування. Пояснення розмірів і місткість тому доступні при наведенні на показник; знак ! позначає неповний результат. Заголовок карти й таблиця показують поточну папку та активний фільтр.

ФАЙЛИ ТА ЗНІМКИ
Після успішного видалення нового сканування немає: блок лишається на місці, отримує сіре штрихування та хрестик, файлові дії вимикаються. Таблиця й розміри зберігають стан останнього сканування з явною позначкою. Щоб оновити дані, натисніть «Сканувати» або виберіть диск.
Файли відкриваються системною програмою. Видалення потребує вашого підтвердження та використовує стандартний механізм Windows. Корінь сканування й основні системні папки захищені.
Знімки .canopy містять шляхи та метадані, але не вміст файлів. Відкриваються лише для перегляду. Для файлових дій натисніть F5. Формати старої SequoiaView .tre/.xml не імпортуються.
CSV експортує поточну папку рекурсивно з активними фільтрами. PNG зберігає поточну карту.

СПИТАЙ AI ПРО ЦЕ
Кнопка в деталях відкриває звичайний chatgpt.com із коротким запитом українською або англійською: що це, чи безпечно видаляти й як краще очистити місце. Просимо три пункти до 80 слів. API-ключ і платний API не потрібні.
Передаємо назву, розширення і шлях; вміст файла не читається. Перед передачею локально замінюються особисті частини: користувач у Users, Documents and Settings, home/homes/Profiles; відомий поточний username; назви сервера й приватного мережевого ресурсу; організація в OneDrive/Dropbox; пошта, телефон, SID та профіль браузера. Довільні підпапки всередині особистих Documents/Desktop/Downloads та подібних каталогів профілю, хмарних папок і явно приватних Clients/Medical/Taxes тощо стають private-folder. Впізнавані технічні частини й назва файла з розширенням залишаються; у самій назві замінюються лише впізнавані особисті ідентифікатори. Це локальні правила, а не універсальний розпізнавач приватних даних: очищений шлях видно під кнопкою, весь запит — при наведенні.
Якщо ChatGPT не підставив текст, правий клік на кнопці → «Копіювати запит». Звичайне натискання не змінює буфер обміну. Жодне виділення або наведення саме не передає інформацію.

КЛАВІШІ
Ctrl+O — обрати папку                 Ctrl+L — адресний рядок
Ctrl+F — пошук                       F5 — оновити відкриту папку
Alt+← / Alt+→ — назад / уперед        Alt+↑ — на рівень вище
Alt+Home — усі диски                 Escape — зупинити сканування
Ctrl+S — зберегти знімок              Ctrl+Shift+O — відкрити знімок
F2 — перейменувати                   Delete — видалити з підтвердженням
Стрілки на карті — вибрати файл       Enter — перейти до папки

ПРИВАТНІСТЬ
Сканування не надсилає результати в інтернет. Лише явне натискання «Спитай AI про це» відкриває браузер із локально очищеним запитом. Налаштування й журнал помилок зберігаються в %LOCALAPPDATA%\Canopy-GPU-Test. Сканування читає метадані; змінюють файли лише явно вибрані дії.

Це незалежна реалізація ідеї SequoiaView, а не продукт її авторів. Перевага у швидкості над іншими програмами потребує порівняння на однакових даних.
""")) { Owner = this }.ShowDialog();
    }
    private async void SaveSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (result is null || scanning) { StatusText.Text = UiText.T("Завершіть сканування перед збереженням."); return; }
        var dialog = new SaveFileDialog { Title = UiText.T("Зберегти знімок"), Filter = UiText.T("Знімок Canopy|*.canopy"), FileName = "Canopy-" + DateTime.Now.ToString("yyyy-MM-dd-HHmm") };
        if (dialog.ShowDialog(this) != true) return;
        var source = result;
        try { StatusText.Text = UiText.T("Зберігаю знімок…"); await Task.Run(() => Snapshot.Save(source, dialog.FileName)); StatusText.Text = UiText.T("Знімок збережено: ") + dialog.FileName; }
        catch (Exception ex) { ShowError(ex); }
    }
    private async void LoadSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (scanning || fileOperation) return;
        var dialog = new OpenFileDialog { Title = UiText.T("Відкрити знімок"), Filter = UiText.T("Знімок Canopy|*.canopy") };
        if (dialog.ShowDialog(this) == true) await LoadSnapshotPathAsync(dialog.FileName);
    }
    public async Task LoadSnapshotPathAsync(string path, bool quiet = false)
    {
        if (fileOperation) return;
        CancelBackgroundWork(); backgroundStopped = false;
        long generation = operationGeneration;
        var localCts = new CancellationTokenSource(); scanCts = localCts;
        scanning = true; SetScanningControls(true);
        StatusText.Text = UiText.T("Завантажую знімок…");
        ScanProgressText.Text = StatusText.Text;
        try
        {
            var loaded = await Task.Run(() => Snapshot.Load(path, localCts.Token), localCts.Token);
            if (generation != operationGeneration || localCts.IsCancellationRequested) return;
            loadedSnapshotPath = Path.GetFullPath(path);
            settings.PendingScanRoot = null;
            result = loaded; viewIndex = null; history.Clear(); historyPosition = -1;
            ResetVolumeUsage();
            scanning = false; SetScanningControls(false); UpdateSummary(); await NavigateAsync(loaded.Root);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (generation == operationGeneration)
            {
                if (quiet) StatusText.Text = UiText.T("Не вдалося відновити знімок. Виберіть диск або відкрийте інший знімок.");
                else ShowError(ex);
            }
        }
        finally
        {
            if (generation == operationGeneration) { scanning = false; SetScanningControls(false); }
            if (ReferenceEquals(scanCts, localCts)) scanCts = null;
            localCts.Dispose();
        }
    }
    private async void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (current is null || viewIndex is null || scanning) { StatusText.Text = UiText.T("Спочатку виконайте сканування."); return; }
        var dialog = new SaveFileDialog { Title = UiText.T("Експортувати поточну папку"), Filter = UiText.T("Таблиця CSV|*.csv"), FileName = "Canopy-report.csv" };
        if (dialog.ShowDialog(this) != true) return;
        var source = current; var index = viewIndex;
        try { StatusText.Text = UiText.T("Експортую…"); await Task.Run(() => Snapshot.ExportCsv(source, index, dialog.FileName)); StatusText.Text = UiText.T("CSV збережено: ") + dialog.FileName; }
        catch (Exception ex) { ShowError(ex); }
    }
    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (current is null || Map.ActualWidth < 1 || scanning) return;
        var dialog = new SaveFileDialog { Title = UiText.T("Зберегти карту"), Filter = UiText.T("Зображення PNG|*.png"), FileName = "Canopy-map.png" };
        if (dialog.ShowDialog(this) != true) return;
        try { SaveVisual(Map, dialog.FileName, (int)Math.Ceiling(Map.ActualWidth), (int)Math.Ceiling(Map.ActualHeight)); StatusText.Text = UiText.T("Карту збережено."); }
        catch (Exception ex) { ShowError(ex); }
    }
}
