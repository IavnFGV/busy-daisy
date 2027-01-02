using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>--recordings --text-check --shots folder: the button «Текст» and its window.</summary>
internal sealed partial class RecordingsDemo
{
    private bool? gaps;
    private bool longGap;
    private bool partly;
    private string? refusal;
    private string? previousText;
    private readonly Dictionary<int, string> fixes = [];

    private string Said(int row, string text) => gaps == true && row == 1 ? "" : gaps == false && text == "" ? "Там осыпь." : text;

    private async Task CheckText()
    {
        Directory.CreateDirectory(shots!);
        async Task Until(Func<bool> done) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(30); await Task.Delay(150); }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T found) yield return found;
                foreach (var deep in All<T>(child)) yield return deep;
            }
        }
        var player = window.Player;
        void Shot(string name)
        {
            window.UpdateLayout();
            DemoSnapshot.Save(window, Path.Combine(shots!, $"{name}.png"));
            if (player.Words is { } text) DemoSnapshot.Save(text, Path.Combine(shots!, $"{name}-text.png"));
        }
        (gaps, split) = (true, true);
        window.Width = 900;
        window.Open(calls: true);
        await Task.Delay(300);
        window.CallsPage.OpenRow(Unsplit);
        await Until(() => client.Id == Unsplit && player.IsVisible);
        await FinishPlayerFlight();
        await Task.Delay(1200);
        CheckReading(player.TextButton.IsVisible && player.TextText.Text == Speech.Text("common.text"), "Кнопка «Текст» есть у готовой записи");
        for (var i = 0; i < 8; i++)
        {
            player.TextSign.ShowForShot(.01 + i * TextGlyph.WriteSeconds / 8);
            DemoSnapshot.Save(window, Path.Combine(shots!, $"write-{i}.png"));
        }
        player.TextSign.ShowForShot(0);
        commands.Clear();
        Click(player.TextButton);
        await Until(() => player.Words != null);
        var words = player.Words!;
        CheckReading(words.StateText.Text == Speech.Text("text.not-recognized-named", TextPlan.Places(2)) && commands.Count == 0, "Окошко называет непонятные места и ничего не запускает");
        Shot("gaps");
        Click(All<Button>(words.Places).Last(button => (string)button.Content == Speech.Text("text.show")));
        await Task.Delay(400);
        Shot("shown");
        CheckReading(All<Button>(words.Places).Count(button => (string)button.Content == Speech.Text("text.show")) == 2, "У каждого места есть «Показать»");
        Click(words.AgainButton);
        await Until(() => commands.Count > 0);
        CheckReading(commands[0].Contains("find_text"), "Непонятные места распознаются по отдельной кнопке");
        void Hear(string state, double? at) => core.Say(new { type = "work", work = new { call = Unsplit, job = "text", state, queue = 0, at_s = at, duration_s = 55.0, seq = ++voicesSeq } });
        Hear("queued", null);
        Hear("working", 22);
        await Until(() => player.TextText.Text == "40 %");
        await Task.Delay(700);
        CheckReading(player.IsVisible && words.ShareText.Text == "40 %" && words.StopButton.IsVisible && !words.AgainButton.IsVisible, "Процент в кнопке и в окошке, плеер на месте");
        Shot("again");
        gaps = null;
        Hear("done", 55);
        core.Say(new { type = "session_started", session = Session(Unsplit) });
        var heard = Speech.Text("text.more-recognized", TextPlan.Places(1)) + Speech.Text("text.left", 1);
        await Until(() => words.StateText.Text == heard);
        CheckReading(words.StateText.Text == heard, "Окошко говорит, сколько мест стало понятно");
        await Task.Delay(500);
        Shot("heard");
        var path = Path.Combine(shots!, "saved.txt");
        words.SaveTo(path);
        await Until(() => (string)words.SaveButton.Content == Speech.Text("text.saved"));
        CheckReading(File.ReadAllText(path).Contains(Speech.Text("minutes.not-recognized")), "Текст сохранён в файл, непонятое в нём отмечено");
        Click(player.WhoButton);
        await Until(() => player.Words == null);
        CheckReading(player.Words == null, "«Кто говорит» закрывает окошко «Текст»");
        player.People?.Close();
        Click(player.TextButton);
        await Until(() => player.Words != null);
        words = player.Words!;
        commands.Clear();
        Click(words.WholeButton);
        await Until(() => commands.Count > 0);
        CheckReading(commands[0].Contains("recognize_again"), "Вся запись распознаётся заново по своей кнопке");
        void Stage(string stage) => core.Say(new { type = "file_jobs", file_jobs = Jobs().Append(new { call = Unsplit, name = "Запись.mp4", state = stage == "done" ? "done" : "running", stage, processed_s = 55.0, duration_s = 55.0, progress = (double?)null, error = (object?)null, stages = (object?)null }).ToArray() });
        Stage("again");
        Hear("working", 33);
        await Until(() => words.ShareText.Text == "60 %");
        CheckReading(words.StateText.Text == Speech.Text("text.transcribing-again-the-previous-text") && !words.WholeButton.IsVisible && player.IsVisible, "Пока распознаём заново, виден прежний текст");
        await Task.Delay(500);
        Shot("whole");
        (gaps, previousText) = (false, "earlier");
        core.Say(new { type = "session_started", session = Session(Unsplit) });
        Hear("done", 55);
        Stage("done");
        await Until(() => words.StateText.Text.StartsWith(Speech.Text("text.transcribed-again")));
        CheckReading(words.StateText.Text == Speech.Text("text.transcribed-again") && (string)words.RestoreButton.Content == Speech.Text("text.bring-back-the-previous-text") && words.RestoreButton.IsVisible, "После нового распознавания можно вернуть прежний текст");
        await Task.Delay(500);
        Shot("whole-done");
        commands.Clear();
        Click(words.RestoreButton);
        await Until(() => commands.Count > 0);
        (gaps, previousText) = (null, "later");
        core.Say(new { type = "session_started", session = Session(Unsplit) });
        await Until(() => (string)words.RestoreButton.Content == Speech.Text("text.bring-back-the-new-text"));
        CheckReading(commands[0].Contains("restore_text") && words.StateText.Text == Speech.Text("text.the-previous-text-is-back"), "Прежний текст вернулся, новый остался рядом");
        Shot("whole-back");
        Click(player.TextButton);
        await Until(() => player.Words == null);
        previousText = null;
        gaps = false;
        core.Say(new { type = "session_started", session = Session(Unsplit) });
        await Task.Delay(500);
        Click(player.TextButton);
        await Until(() => player.Words != null);
        CheckReading(player.Words!.StateText.Text == Speech.Text("text.everything-is-recognized"), "Без непонятных мест окошко говорит «Распознано всё»");
        Shot("all");
        Click(player.TextButton);
        await Until(() => player.Words == null);
        CheckReading(player.Words == null, "Следующее нажатие закрывает окошко");
        window.Width = window.MinWidth;
        await Task.Delay(250);
        Shot("narrow");
        CheckReading(player.SpeedButton.TranslatePoint(new(player.SpeedButton.ActualWidth, 0), player).X <= player.ActualWidth + .5, "Три кнопки помещаются в узком окне");
        window.Width = 900;
        await CheckFix();
        await CheckCall();

        async Task CheckCall()
        {
            (gaps, longGap, previousText) = (true, true, null);
            window.Open(calls: true);
            await Task.Delay(300);
            window.CallsPage.OpenRow(Recorded);
            await Until(() => client.Id == Recorded && player.IsVisible);
            await FinishPlayerFlight();
            await Task.Delay(1200);
            CheckReading(client.File == null && client.Feed.Any(row => row.Mine), "Это звонок, записанный программой, а не файл");
            Click(player.TextButton);
            await Until(() => player.Words != null);
            words = player.Words!;
            CheckReading(words.AgainButton.IsVisible && words.WholeButton.IsVisible, "У звонка есть обе кнопки");
            Shot("call");
            commands.Clear();
            refusal = "Звука этого звонка нет, распознавать заново нечего. Текст остался прежним.";
            Click(words.WholeButton);
            await Until(() => words.StateText.Text == refusal);
            CheckReading(words.StateText.Text == refusal && words.WholeButton.IsVisible, "Отказ говорит причину рядом с кнопкой");
            await Task.Delay(300);
            Shot("call-refused");
            refusal = null;
            commands.Clear();
            Click(words.AgainButton);
            await Until(() => commands.Count > 0);
            CheckReading(commands[0].Contains("find_text"), "Непонятные места звонка распознаются по своей кнопке");
            void Said(string state, double? at) => core.Say(new { type = "work", work = new { call = Recorded, job = "text", state, queue = 0, at_s = at, duration_s = 55.0, seq = ++voicesSeq } });
            Said("queued", null);
            Said("working", 22);
            await Until(() => player.TextText.Text == "40 %");
            CheckReading(player.IsVisible && words.StopButton.IsVisible && !words.WholeButton.IsVisible && client.Feed.Count > 1, "Пока слушаем, разговор и плеер на месте");
            await Task.Delay(500);
            Shot("call-again");
            (gaps, longGap, partly) = (false, false, true);
            core.Say(new { type = "session_started", session = Session(Recorded) });
            Said("done", 55);
            await Until(() => words.AgainButton.IsVisible);
            CheckReading(words.AgainButton.IsVisible && words.Places.Children.Count == 1, "Остаток внутри фразы тоже можно распознать отдельно");
            await Task.Delay(300);
            Shot("call-partly");
            commands.Clear();
            Click(words.AgainButton);
            await Until(() => commands.Count > 0);
            CheckReading(commands[0].Contains("find_text"), "Остаток распознаётся той же кнопкой");
            Said("working", 22);
            await Until(() => words.StopButton.IsVisible);
            partly = false;
            core.Say(new { type = "session_started", session = Session(Recorded) });
            Said("done", 55);
            await Until(() => words.StateText.Text.EndsWith(Speech.Text("text.now-everything-is-recognized")));
            CheckReading(words.StateText.Text.EndsWith(Speech.Text("text.now-everything-is-recognized")), "У звонка распознано всё");
            Shot("call-heard");
            Click(player.TextButton);
            await Until(() => player.Words == null);
        }

        async Task CheckFix()
        {
            var feed = window.Feed;
            FeedRow Row(int id) => client.Feed.First(row => row.Utterance == id);
            void ShotFix(string name)
            {
                window.UpdateLayout();
                DemoSnapshot.Save(window, Path.Combine(shots!, $"{name}.png"));
                if (feed.FixPopup is not { IsOpen: true, Child: FrameworkElement card }) return;
                var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)card.ActualWidth * 2, (int)card.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
                picture.Render(card);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(picture) } };
                using var file = File.Create(Path.Combine(shots!, $"{name}-field.png"));
                png.Save(file);
            }
            gaps = longGap = true;
            core.Say(new { type = "session_started", session = Session(Unsplit) });
            await Until(() => Row(1).Part.Text == "");
            feed.ShowRow(Row(0));
            await Task.Delay(400);
            CheckReading(Row(1).Unheard && All<TextBlock>(feed).Any(block => block.IsVisible && block.Text == MinutesText.Unheard(Row(1))), "Длинное место без текста говорит, докуда оно");
            ShotFix("unheard");
            var heard = Row(0).Part.Text;
            FrameworkElement Bubble() => (FrameworkElement)feed.FeedList.ItemContainerGenerator.ContainerFromItem(Row(0));
            var menu = feed.RowMenu(Bubble(), Row(0), keyboard: true);
            CheckReading(menu.Items.Count == 2, "В меню реплики – исправить и скопировать");
            commands.Clear();
            feed.OpenFix(Row(0));
            await Until(() => feed.FixPopup.IsOpen && feed.FixBox.Text != "");
            CheckReading(feed.FixBox.Text == heard && !feed.FixReturn.IsVisible && commands.Count == 0, "Поле открылось с текстом реплики");
            feed.FixBox.Text = " ";
            CheckReading(!feed.FixSave.IsEnabled, "Пустой текст сохранить нельзя");
            feed.FixBox.Text = "Недописанное";
            ShotFix("fix-open");
            feed.CloseMenu();
            await Until(() => !feed.FixPopup.IsOpen);
            feed.OpenFix(Row(0));
            await Until(() => feed.FixPopup.IsOpen);
            CheckReading(feed.FixBox.Text == "Недописанное" && commands.Count == 0, "Щелчок мимо поля не теряет набранное");
            feed.FixBox.Text = "Исправленные слова этой реплики.";
            Click(feed.FixSave);
            await Until(() => Row(0).Part.Heard != null);
            CheckReading(Row(0).Part.Text == "Исправленные слова этой реплики." && Row(0).Part.Heard == heard, "Исправленное видно, слова модели сохранены");
            await Task.Delay(300);
            CheckReading(All<TextBlock>(feed.FeedList).Count(text => text.Name == "Fixed" && text.IsVisible) == 1, "Отметка «исправлено» только у этой реплики");
            CheckReading(feed.RowMenu(Bubble(), Row(0), keyboard: true).Items.Count == 3, "В меню появилось «Как расслышала модель»");
            feed.OpenFix(Row(0));
            await Until(() => feed.FixPopup.IsOpen);
            await Task.Delay(200);
            CheckReading(feed.FixReturn.IsVisible && feed.FixHeard.Text == Speech.Text("feed.heard", heard), "В поле видно, что расслышала модель");
            ShotFix("fix-again");
            Click(feed.FixReturn);
            await Until(() => Row(0).Part.Heard == null);
            CheckReading(Row(0).Part.Text == heard, "Слова модели вернулись");
            feed.OpenFix(Row(1));
            await Until(() => feed.FixPopup.IsOpen);
            feed.FixBox.Text = "Вписано вручную.";
            Click(feed.FixSave);
            await Until(() => Row(1).Part.Text != "");
            CheckReading(Row(1).Part.Heard == "" && TextPlan.Gaps(client.Feed).All(gap => gap.Row.Utterance != 1), "Непонятое место заполнено вручную");
            await Task.Delay(300);
            ShotFix("fix-gap");
            Click(player.TextButton);
            await Until(() => player.Words != null);
            commands.Clear();
            var subtitles = Path.Combine(shots!, "saved.srt");
            player.Words!.SaveTo(subtitles);
            await Until(() => File.Exists(subtitles) && new FileInfo(subtitles).Length > 0);
            CheckReading(commands.Single().Contains("\"srt\"") && File.ReadAllText(subtitles).Contains("-->"), "Субтитры сохранены");
            Click(player.TextButton);
            fixes.Clear();
        }
    }
}
