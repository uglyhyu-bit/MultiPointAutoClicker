using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace MultiPointAutoClicker;

public sealed class RecordedActionRow
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public string X { get; init; } = "—";
    public string Y { get; init; } = "—";
    public string Duration { get; init; } = "—";
}

public partial class RecorderWindow : Window
{
    private readonly RecorderService _recorder = new();
    private readonly ObservableCollection<RecordedActionRow> _rows = new();
    private CancellationTokenSource? _playback;
    private IReadOnlyList<AutomationAction> _actions = Array.Empty<AutomationAction>();

    public RecorderWindow()
    {
        InitializeComponent();
        ActionsGrid.ItemsSource = _rows;
        Closing += (_, _) => { _playback?.Cancel(); _recorder.Dispose(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F9) { StopPlayback(); e.Handled = true; } };
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StopPlayback();
            _recorder.Start();
            RecordButton.IsEnabled = false;
            StopRecordButton.IsEnabled = true;
            PlayButton.IsEnabled = false;
            RecorderStatus.Text = "Идёт запись: левые клики мыши и нажатия клавиш.";
        }
        catch (Exception ex) { RecorderStatus.Text = "Ошибка записи: " + ex.Message; }
    }

    private void StopRecord_Click(object sender, RoutedEventArgs e)
    {
        _actions = _recorder.Stop().ToArray();
        RefreshRows();
        RecordButton.IsEnabled = true;
        StopRecordButton.IsEnabled = false;
        PlayButton.IsEnabled = _actions.Count > 0;
        RecorderStatus.Text = $"Запись остановлена · действий: {_actions.Count}.";
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_actions.Count == 0) return;
        _playback = new CancellationTokenSource();
        PlayButton.IsEnabled = false;
        StopPlayButton.IsEnabled = true;
        RecorderStatus.Text = "Воспроизведение… F9 — остановить.";
        try { await AutomationEngine.ExecuteAsync(_actions, _playback.Token); RecorderStatus.Text = "Воспроизведение завершено."; }
        catch (OperationCanceledException) { RecorderStatus.Text = "Воспроизведение остановлено."; }
        catch (Exception ex) { RecorderStatus.Text = "Ошибка воспроизведения: " + ex.Message; }
        finally { AutomationEngine.ReleaseLeftMouse(); _playback?.Dispose(); _playback = null; PlayButton.IsEnabled = _actions.Count > 0; StopPlayButton.IsEnabled = false; }
    }

    public void HandleGlobalStopHotkey()
    {
        StopPlayback();
        if (_recorder.IsRecording) StopRecord_Click(this, new RoutedEventArgs());
    }

    private void StopPlay_Click(object sender, RoutedEventArgs e) => StopPlayback();
    public void StopPlayback() => _playback?.Cancel();

    private void RefreshRows()
    {
        _rows.Clear();
        for (var i = 0; i < _actions.Count; i++)
        {
            var a = _actions[i];
            var name = a.Type switch { AutomationActionType.Delay => "Пауза", AutomationActionType.MouseClick => "Левый клик", AutomationActionType.KeyPress => $"Клавиша VK {a.VirtualKey}", _ => a.Type.ToString() };
            _rows.Add(new RecordedActionRow { Index = i + 1, Name = name, X = a.Type == AutomationActionType.MouseClick ? a.X.ToString() : "—", Y = a.Type == AutomationActionType.MouseClick ? a.Y.ToString() : "—", Duration = a.DurationMs > 0 ? a.DurationMs.ToString() : "—" });
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder.IsRecording) { RecorderStatus.Text = "Сначала останови запись."; return; }
        var dialog = new SaveFileDialog { Filter = "Сценарий MultiPoint (*.mpa)|*.mpa|JSON (*.json)|*.json", DefaultExt = ".mpa", FileName = "Моя запись.mpa" };
        if (dialog.ShowDialog(this) != true) return;
        File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(_actions, new JsonSerializerOptions { WriteIndented = true }));
        RecorderStatus.Text = "Запись сохранена.";
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Сценарий MultiPoint (*.mpa;*.json)|*.mpa;*.json|Все файлы (*.*)|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var loaded = JsonSerializer.Deserialize<List<AutomationAction>>(File.ReadAllText(dialog.FileName)) ?? new();
            if (loaded.Count > 100000) throw new InvalidDataException("В файле слишком много действий.");
            foreach (var a in loaded)
            {
                if (!Enum.IsDefined(a.Type) || a.DurationMs < 0 || a.DurationMs > 86_400_000 ||
                    (a.Type == AutomationActionType.KeyPress && a.VirtualKey == 0) ||
                    (a.Type == AutomationActionType.MouseClick && a.DurationMs == 0))
                    throw new InvalidDataException("Файл содержит некорректное действие.");
            }
            _actions = loaded;
            RefreshRows();
            PlayButton.IsEnabled = _actions.Count > 0;
            RecorderStatus.Text = $"Загружено действий: {_actions.Count}.";
        }
        catch (Exception ex) { RecorderStatus.Text = "Не удалось открыть файл: " + ex.Message; }
    }
}