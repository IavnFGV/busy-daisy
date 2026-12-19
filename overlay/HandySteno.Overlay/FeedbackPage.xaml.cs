using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AppSupport;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>A message to the developer. What is shown before sending is exactly what is sent.</summary>
public partial class FeedbackPage : UserControl
{
    private Feedback? feedback;
    private byte[]? report; // Built once for the current text, so a repeated attempt is recognised by the server.
    private string? file;

    public event Action? Sent;

    public FeedbackPage() => InitializeComponent();

    public void Use(CallSupport support)
    {
        feedback = support.Feedback;
        MessageBox.MaxLength = Feedback.MaxText;
        Draw();
    }

    /// <param name="message">Goes before what the user has already written.</param>
    public void Problem(string? message = null)
    {
        if (!Form.IsEnabled) return; // Still sending.
        ProblemChoice.IsChecked = true;
        if (message != null && !MessageBox.Text.Contains(message))
            MessageBox.Text = MessageBox.Text.Trim() == "" ? message : $"{message}\n\n{MessageBox.Text}";
        ShowForm();
        ShowMessage();
    }

    internal bool FocusCurrent()
    {
        if (Finished.IsVisible) return AgainButton.Focus();
        return PreviewBox.IsVisible ? PreviewBox.Focus() : MessageBox.Focus();
    }

    private void Draw()
    {
        if (feedback == null) return; // Still being created from XAML.
        var preview = PreviewBox.Visibility == Visibility.Visible;
        AutomationProperties.SetName(MessageBox, ProblemChoice.IsChecked == true ? "Что случилось" : "Что предлагаете");
        PreviewButton.Content = preview ? "Вернуться к сообщению" : "Посмотреть, что уйдёт";
        SendButton.Content = !Form.IsEnabled ? "Отправляем…" : feedback.CanSend ? "Отправить" : "Сохранить в файл";
        SendButton.ToolTip = feedback.CanSend ? null : "Эта сборка сделана вручную, отправка в ней не подключена";
        SendButton.IsEnabled = !string.IsNullOrWhiteSpace(MessageBox.Text);
    }

    private void Edited(object sender, RoutedEventArgs e)
    {
        (report, file) = (null, null);
        if (feedback != null) ShowMessage();
    }

    private void ShowMessage()
    {
        PreviewBox.Visibility = Visibility.Collapsed;
        MessageBox.Visibility = Visibility.Visible;
        Draw();
    }

    private byte[] Report() => report ??= feedback!.Build(ProblemChoice.IsChecked == true, MessageBox.Text, ContactBox.Text);

    private void TogglePreview(object sender, RoutedEventArgs e)
    {
        var show = PreviewBox.Visibility != Visibility.Visible;
        if (show) PreviewBox.Text = Feedback.Describe(Report());
        PreviewBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        MessageBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        Draw();
    }

    private async void Send(object sender, RoutedEventArgs e)
    {
        var sending = Report();
        if (!feedback!.CanSend)
        {
            file = null; // Earlier saved messages are the user's now.
            Keep(sending, "Сообщение сохранено. Передайте этот файл разработчику.");
            return;
        }
        Form.IsEnabled = false;
        Draw();
        file = Store(sending); // Closing the window while sending must not lose the message.
        try
        {
            await feedback.SendAsync(sending);
            Forget();
            Finish("Отправлено. Спасибо!", sent: true);
        }
        catch (SendException error)
        {
            Keep(sending, $"{error.Message} Сообщение сохранено в файл, его можно передать разработчику самому.");
        }
        finally
        {
            Form.IsEnabled = true;
            Draw();
        }
    }

    private void Keep(byte[] sending, string message)
    {
        file ??= Store(sending);
        Finish(file != null ? message : "Не удалось ни отправить, ни сохранить сообщение. Текст остался в форме.", sent: false);
    }

    private string? Store(byte[] sending)
    {
        Forget(); // The same message from the previous attempt.
        try { return feedback!.Save(sending); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Forget()
    {
        try { if (file != null) File.Delete(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // An extra copy does no harm.
        file = null;
    }

    private void Finish(string message, bool sent)
    {
        if (sent)
        {
            file = null;
            MessageBox.Clear();
        }
        FinishedText.Text = message;
        FinishedText.SetResourceReference(TextBlock.ForegroundProperty, !sent && file == null ? "Warning" : "Ink");
        AgainButton.Content = sent ? "Написать ещё" : "Вернуться к сообщению";
        FileButton.Visibility = file != null ? Visibility.Visible : Visibility.Collapsed;
        Form.Visibility = Visibility.Collapsed;
        Finished.Visibility = Visibility.Visible;
        if (sent) Sent?.Invoke();
    }

    private void ShowForm()
    {
        Finished.Visibility = Visibility.Collapsed;
        Form.Visibility = Visibility.Visible;
    }

    private void Again(object sender, RoutedEventArgs e)
    {
        ShowForm();
        MessageBox.Focus();
    }

    private void ShowFile(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\""))?.Dispose();
}
