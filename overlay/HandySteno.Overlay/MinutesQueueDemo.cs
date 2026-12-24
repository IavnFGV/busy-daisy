using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace HandySteno.Overlay;

internal sealed partial class RecordingsDemo
{
    private SemaphoreSlim? queueSteps;

    private async Task CheckMinutesQueue()
    {
        Directory.CreateDirectory(shots!);
        var theme = ((App)Application.Current).Dark ? "dark" : "light";
        var page = window.CallsPage;
        const string Contractor = "20000000-podryadchik", Sound = "20000000-zvuk", Old = "20000000-staroe";
        queueSteps = new SemaphoreSlim(0);
        async Task Until(Func<bool> done)
        {
            for (var i = 0; i < 200 && !done(); i++) await Task.Delay(50);
            if (!done()) throw new InvalidOperationException("Не дождались состояния очереди.");
        }
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Shots(string state)
        {
            foreach (var width in new[] { 420, 900 })
            {
                window.MinWidth = 300;
                window.Width = width;
                await Task.Delay(200);
                Save($"queue-{state}-{width}-{theme}.png");
            }
        }
        IInputElement? Focused() => FocusManager.GetFocusedElement(window);
        await Until(() => client.Calls != null);
        await Task.Delay(1000);
        window.Activate();
        foreach (var id in new[] { Contractor, Sound, Old }) page.SelectDemo(id);
        page.QueueMinutesButton.Focus();
        Click(page.QueueMinutesButton);
        await Until(() => Focused() == page.QueueCancel);
        CheckReading(page.QueueQuestion.IsVisible && Focused() == page.QueueCancel, "Фокус на «Отмена»");
        CheckReading(page.QueueQuestionText.Text.Contains(BulkDelete.Records(3, genitive: true)) && page.QueueConsentText.Text == Speech.Text("calls.model-the-text-of-these", "demo"), "Местная модель");
        await Shots("local");
        page.QueueModel.SelectedIndex = 1;
        CheckReading(page.QueueConsentText.Text.Contains("Gemini") && page.QueueConsentText.Text.Contains("demo.invalid"), "Облачная модель и адрес");
        await Shots("cloud");
        (Focused() ?? window).RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
            Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        CheckReading(!page.QueueQuestion.IsVisible && Focused() == page.QueueMinutesButton, "Esc возвращает фокус");
        Click(page.QueueMinutesButton);
        Click(page.QueueConfirm);
        await Until(() => page.QueueProgress.IsVisible && client.MinutesQueue.Any(item => item.State == "running"));
        CheckReading(page.QueueRows.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Button>())
            .All(button => AutomationProperties.GetName(button).StartsWith(Fixed("calls.remove-from-the-queue"))), "Кнопки названы для диктора");
        await Shots("running");

        while (!client.MinutesQueue.Any(item => item.State == "failed"))
        {
            var current = client.MinutesQueue.First(item => item.State == "running").Call;
            queueSteps.Release();
            await Until(() => client.MinutesQueue.Any(item => item.Call == current && !item.Active));
        }
        await Until(() => client.MinutesQueue.Any(item => item.State == "running"));
        CheckReading(client.MinutesQueue.Any(item => item.State == "done") && Equals(page.QueueStop.Content, Speech.Text("calls.stop-the-queue")), "Сбой в середине, очередь продолжилась");
        await Shots("failure");
        Click(page.QueueStop);
        await Until(() => !client.MinutesQueue.Any(item => item.Active) && Equals(page.QueueStop.Content, Speech.Text("common.hide")));
        queueSteps.Release();
        CheckReading(client.MinutesQueue.Any(item => item.State == "stopped"), "Очередь остановлена");
        await Shots("stopped");

        Click(page.QueueStop);
        CheckReading(!page.QueueProgress.IsVisible && page.WorkingButton.IsVisible, "Итог скрыт, другая работа осталась");
        foreach (var id in jobs.Keys.ToArray()) Finish(id, openSession: false);
        await client.ListCallsAsync();
        await Until(() => !page.WorkingButton.IsVisible);
        CheckReading(!page.QueueProgress.IsVisible, "Без другой работы кнопка исчезла");
        foreach (var id in new[] { Contractor, Old }) page.SelectDemo(id);
        Click(page.QueueMinutesButton);
        Click(page.QueueConfirm);
        await Until(() => page.QueueProgress.IsVisible && client.MinutesQueue.Any(item => item.State == "running"));
        CheckReading(client.MinutesQueue.Any(item => item.State == "skipped"), "Следующая очередь видна, готовый протокол пропущен");
        queueSteps.Release();
        await Until(() => !client.MinutesQueue.Any(item => item.Active) && Equals(page.QueueStop.Content, Speech.Text("common.hide")));
        CheckReading(client.MinutesQueue.Any(item => item.State == "done"), "Следующая очередь завершилась");
        await Shots("result");
        Click(page.QueueStop);
        CheckReading(!page.QueueProgress.IsVisible && !page.WorkingButton.IsVisible, "Итог следующей очереди скрыт");
        await Shots("hidden");
    }
}
