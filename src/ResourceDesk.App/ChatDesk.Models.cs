using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ResourceDesk.Core;

namespace ResourceDesk.App;

public partial class ChatDesk
{
    IReadOnlyList<ChatModel> _models = [];
    ChatModelSettings? _modelSettings;
    string? _modelThread;
    bool _modelBusy, _bindingModels, _applyingModel;
    int _modelGeneration;
    readonly HashSet<string> _modelUncertain = [];
    bool ModelDirty => _modelSettings != null && ModelPicker.SelectedItem is ChatModel model &&
        (model.Id != _modelSettings.Model || EffortPicker.SelectedItem as string != _modelSettings.Effort);

    void ResetModelEditor()
    {
        _modelGeneration++; _modelSettings = null; _modelThread = null; _modelBusy = false; ModelEditor.Visibility = Visibility.Collapsed;
        _bindingModels = true; ModelPicker.ItemsSource = null; EffortPicker.ItemsSource = null; _bindingModels = false;
        ModelHint.Text = "Applies to the next turn. Current work keeps its model.";
        UpdateModelControls();
    }
    void UpdateModelControls()
    {
        if (ModelPicker == null) return;
        bool target = _selected != null && !_selected.Entry.Archived;
        ModelHeaderButton.IsEnabled = EffortHeaderButton.IsEnabled = target && !_applyingModel;
        bool connected = _connection?.Connected == true && _states.GetValueOrDefault(_selected?.Id ?? "")?.Fresh == true;
        bool canEdit = target && !_sending && !_modelBusy && !_applyingModel && (_demo || connected) && _modelThread == _selected?.Id && _modelSettings?.Provider is null or "openai";
        ModelPicker.IsEnabled = EffortPicker.IsEnabled = canEdit && _modelSettings != null && _outbox.Get(_selected!.Id) == null;
        ModelPicker.ToolTip = EffortPicker.ToolTip = _selected != null && _outbox.Get(_selected.Id) != null ? "Remove the queued message before changing its chat model." : "Choose from Codex’s cached model catalog, then Apply to chat.";
        ApplyModelButton.IsEnabled = !_demo && canEdit && ModelDirty && EffortPicker.SelectedItem != null && _outbox.Get(_selected!.Id) == null;
        ReloadModelsButton.IsEnabled = !_demo && target && !_modelBusy && !_applyingModel && !_sending;
    }
    void BindModelSettings(ChatModelSettings settings)
    {
        _modelSettings = settings; _modelThread = _selected?.Id; _bindingModels = true;
        ModelPicker.ItemsSource = _models;
        ModelPicker.SelectedItem = _models.FirstOrDefault(m => m.Id == settings.Model);
        var selected = ModelPicker.SelectedItem as ChatModel;
        EffortPicker.ItemsSource = selected?.Efforts;
        EffortPicker.SelectedItem = selected?.Efforts.Contains(settings.Effort ?? "") == true ? settings.Effort : selected?.DefaultEffort;
        _bindingModels = false;
        ModelHint.Text = settings.Provider is not (null or "openai") ? "This provider must be configured in Codex." :
            $"Saved: {settings.Model} · {settings.Effort ?? "default"}. Next turn only; Steer keeps the active model.";
        if (ModelPicker.SelectedItem == null) ModelHint.Text += " Choose a model from the cached Codex catalog.";
    }
    async Task ReloadModelSettingsAsync()
    {
        if (_demo || _selected == null || _selected.Entry.Archived || _connection?.Connected != true || _modelBusy || _applyingModel || _sending) return;
        var row = _selected; var connection = _connection; int generation = ++_modelGeneration;
        _modelBusy = true; ModelHint.Text = "Reading model choices and this chat’s settings…"; UpdateSend();
        try
        {
            var models = await Task.Run(() => ChatModels.Read());
            var owner = await connection.FindOwnerAsync(row.Id);
            var settings = await connection.ReadModelSettingsAsync(row.Id, owner);
            if (_disposed || generation != _modelGeneration || _selected != row || _connection != connection) return;
            if (_states.GetValueOrDefault(row.Id) is not { Fresh: true } state || state.Owner != owner) throw new IOException("Chat owner unavailable.");
            _models = models; BindModelSettings(settings); _modelUncertain.Remove(row.Id);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (generation == _modelGeneration && _selected == row) { _modelSettings = null; ModelHint.Text = "Model controls unavailable. Refresh models in Codex, then Reload here."; }
        }
        finally { if (generation == _modelGeneration) { _modelBusy = false; UpdateSend(); } }
    }
    void ModelPicker_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_bindingModels || ModelPicker.SelectedItem is not ChatModel model) return;
        string? previous = EffortPicker.SelectedItem as string;
        _bindingModels = true; EffortPicker.ItemsSource = model.Efforts;
        EffortPicker.SelectedItem = previous != null && model.Efforts.Contains(previous) ? previous : model.DefaultEffort;
        _bindingModels = false; ModelChoice_Changed(sender, e);
    }
    void ModelChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_bindingModels || ModelHint == null) return;
        ModelHint.Text = ModelDirty ? "Not applied yet. Apply to chat before sending or queuing with this model." : "Saved settings selected. Current work keeps its model.";
        UpdateSend();
    }
    async void ModelHeader_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null || _selected.Entry.Archived || _applyingModel) return;
        var row = _selected;
        ModelEditor.Visibility = Visibility.Visible;
        if (_modelSettings == null && !_demo) await ReloadModelSettingsAsync();
        if (_selected != row || ModelEditor.Visibility != Visibility.Visible) return;
        var picker = sender == EffortHeaderButton ? EffortPicker : ModelPicker;
        if (picker.IsEnabled) { picker.Focus(); picker.IsDropDownOpen = true; }
    }
    void CloseModel_Click(object sender, RoutedEventArgs e)
    {
        ModelEditor.Visibility = Visibility.Collapsed;
        ModelPicker.IsDropDownOpen = EffortPicker.IsDropDownOpen = false;
        if (!_applyingModel && _modelSettings != null) BindModelSettings(_modelSettings);
        UpdateSend();
    }
    async void ReloadModels_Click(object sender, RoutedEventArgs e) => await ReloadModelSettingsAsync();
    async void ApplyModel_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyModelButton.IsEnabled || _selected == null || _connection == null || _modelSettings == null || ModelPicker.SelectedItem is not ChatModel model || EffortPicker.SelectedItem is not string effort) return;
        var row = _selected; var connection = _connection; var expected = _modelSettings;
        int generation = _modelGeneration; bool dispatched = false;
        _applyingModel = true; _modelBusy = true; ModelHint.Text = "Applying once and verifying in Codex…"; UpdateSend();
        try
        {
            var owner = await connection.FindOwnerAsync(row.Id);
            if (_disposed || _connection != connection || row.Entry.Archived || _outbox.Get(row.Id) != null || _states.GetValueOrDefault(row.Id) is not { Fresh: true } state || state.Owner != owner)
                throw new IOException("Chat changed before model update.");
            // Re-read the catalog at the explicit action, never every render tick.
            var catalog = await Task.Run(() => ChatModels.Read());
            if (!catalog.Any(m => m.Id == model.Id && m.Efforts.Contains(effort))) throw new IOException("Model catalog changed.");
            if (_disposed || _connection != connection || row.Entry.Archived || (_states.GetValueOrDefault(row.Id) is not { Fresh: true } latest || latest.Owner != owner)) throw new IOException("Chat connection changed.");
            dispatched = true;
            var actual = await connection.UpdateModelSettingsAsync(row.Id, owner, expected, model.Id, effort);
            _modelUncertain.Remove(row.Id);
            if (generation == _modelGeneration && _selected == row) { BindModelSettings(actual); ModelEditor.Visibility = Visibility.Collapsed; }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            if (dispatched) _modelUncertain.Add(row.Id);
            if (generation == _modelGeneration && _selected == row) ModelHint.Text = "Change not confirmed. Reload settings or check Codex before sending. No automatic retry.";
        }
        finally { _applyingModel = false; if (generation == _modelGeneration) _modelBusy = false; UpdateSend(); }
    }
}
