using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Binding(string Name, string App, bool Enabled, string Action, float[][][] Samples);
    private sealed record Option(string Id, string Label);
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    private static readonly string[] Modifiers = ["Control", "Shift", "Both"];
    private static readonly string[] Buttons = ["Middle", "Right"];
    private Binding[] bindings = [];
    private Option[] actions = [];
    private string[] approved = [], apps = [];
    private int? editing;
    private readonly List<float[][]> samples = [];
    private readonly PracticePad pad = new();
    private readonly TextBlock draftTitle = Heading("New gesture"), sampleCount = RustyUi.Cell("", true);
    private readonly TextBlock result = Wrap("Loading gestures…"), detail = Hint("");
    private readonly TextBlock validation = Wrap(""), total = Hint(""), sampleHint = Hint("");
    private readonly Button saveGesture = new() { Content = "Save gesture", IsEnabled = false, Style = StyleFor("AccentButtonStyle") };
    private readonly Button saveActivation = new() { Content = "Save activation", IsEnabled = false, Style = StyleFor("AccentButtonStyle") };
    private readonly Button revertActivation = new() { Content = "Revert" };
    private readonly DispatcherTimer validateDraft = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly ProgressBar score = new() { Maximum = 100 };
    private readonly ComboBox testApp = Choice("Simulate foreground app");
    private readonly Button add = new() { Content = "Add stroke to draft", IsEnabled = false };
    private readonly TextBox name = new() { Header = "Name", MaxLength = 48, PlaceholderText = "Name this gesture" };
    private readonly TextBox app = new() { Header = "Foreground app", MaxLength = 128, PlaceholderText = "All apps, or an app.exe" };
    private readonly MenuFlyout choices = new();
    private readonly ComboBox action = Choice("On recognition");
    private readonly CheckBox enabled = new() { Content = "Enabled", IsChecked = true };
    private readonly Border examples = new();
    private readonly TextBox search = new() { PlaceholderText = "Search names, apps or actions" };
    private readonly StackPanel library = new() { Spacing = 6 };
    private readonly ComboBox modifier = Choice("Modifier"), button = Choice("Mouse button");
    private readonly Slider threshold = new() { Minimum = 75, Maximum = 96, StepFrequency = 1 };
    private readonly TextBlock minimum = RustyUi.Cell("", true), sessionState = RustyUi.Cell("Stopped");
    private readonly TextBlock latest = Wrap("Save a gesture to try it outside the practice pad."), review = Wrap("");
    private readonly Panel supportedApps = RustyUi.Toolbar();
    private readonly Button activation = IconButton("\uE713", "Review activation settings");
    private readonly Button preview = new() { Content = "Start preview…", IsEnabled = false, Style = StyleFor("AccentButtonStyle") };
    private readonly Button arm = new() { Content = "Start with shortcuts…", IsEnabled = false };
    private readonly Button startPreview = new() { Content = "Start preview…", IsEnabled = false };
    private readonly Button pause = new() { Content = "Pause", Visibility = Visibility.Collapsed };
    private readonly Button stop = new() { Content = "Stop", Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly List<Action> refreshPages = [];
    private int padVersion, savedThreshold, draftVersion, page;
    private string savedButton = "", savedModifier = "", savedDraft = "", trigger = "";
    private float[][]? candidate;
    private bool loaded, listening, busy, checking, focused = true, switchingApp, configured, shortcutsOn;
    private JsonElement? recovery;
    private Task? reading;

    private static TextBlock Wrap(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Hint(string text)
    {
        var hint = Caption(text);
        hint.TextWrapping = TextWrapping.Wrap;
        return hint;
    }

    private static ComboBox Choice(string header) => new() { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
    private bool DraftDirty => loaded && savedDraft != JsonSerializer.Serialize(Draft());
    private bool ActivationDirty => loaded && (threshold.Value != savedThreshold ||
        modifier.SelectedIndex != Array.IndexOf(Modifiers, savedModifier) || button.SelectedIndex != Array.IndexOf(Buttons, savedButton));

    private void BuildPages()
    {
        BuildShortcutHelp();
        var bar = RustyUi.Toolbar(new Border { MinHeight = 32, Child = sessionState }, startPreview, pause, stop, activation);
        activation.Click += (_, _) => GoTo(2);
        ToolTipService.SetToolTip(pause, "Pause the desktop session (Ctrl+P)");
        ToolTipService.SetToolTip(startPreview, "Preview recognition without sending keys. Save and enable a gesture first.");
        ToolTipService.SetToolTip(saveGesture, "Save gesture (Ctrl+S)");
        ToolTipService.SetToolTip(saveActivation, "Save activation (Ctrl+S)");
        pause.Click += async (_, _) => await GuardAsync(() => SessionAsync("pause"));
        stop.Click += async (_, _) => await GuardAsync(() => SessionAsync("stop"));
        startPreview.Click += async (_, _) => await GuardAsync(() => StartAsync(false));
        void Page(int index, string title, string icon, FrameworkElement body)
        {
            var note = Hint("");
            var failure = Wrap("");
            failure.IsTextSelectionEnabled = true;
            var reset = ActionButton("Back up and reset…", RecoverAsync, true);
            var options = RustyUi.Toolbar(ActionButton("Try again", ReloadAsync),
                ActionButton("Open folder", OpenFolderForRepairAsync), reset);
            var protectedFile = new ScrollViewer { Content = Card(new StackPanel { Spacing = 12, Children = {
                Heading("Settings could not be loaded"), failure, Wrap("The original file is unchanged. Repair it and try again, or move it to a backup and start with an empty library."), options } }) };
            var content = new ContentControl { Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch, IsEnabled = false };
            var view = new Grid { RowSpacing = 8 };
            view.RowDefinitions.Add(new() { Height = GridLength.Auto });
            view.RowDefinitions.Add(new());
            view.Children.Add(note);
            Grid.SetRow(content, 1);
            Grid.SetRow(protectedFile, 1);
            view.Children.Add(content);
            view.Children.Add(protectedFile);
            refreshPages.Add(() =>
            {
                var problem = recovery;
                content.IsEnabled = loaded && !busy && problem == null;
                content.Visibility = ShowIf(problem == null);
                protectedFile.Visibility = ShowIf(problem != null);
                options.IsHitTestVisible = !busy;
                if (problem is JsonElement item)
                {
                    failure.Text = $"{item.GetProperty("error")}\n{item.GetProperty("path")}";
                    reset.IsEnabled = !busy && item.GetProperty("can_reset").GetBoolean();
                }
                note.Text = problem != null ? "" : loaded ? latest.Text : "Loading gestures…";
                note.Visibility = ShowIf(problem == null && (!loaded || index != 2 && latest.Text.Length != 0));
            });
            AddPage(title, icon, view, async () =>
            {
                page = index;
                RefreshPages();
                await EnsureLoadedAsync();
            }, bar);
        }
        Page(0, "Practice", "\uE70F", Practice());
        Page(1, "Gestures", "\uE8B7", Gestures());
        Page(2, "Activation", "\uE713", Activation());
        AddAccelerator(VirtualKey.N, VirtualKeyModifiers.Control, async () => await GuardAsync(() => OpenDraftAsync(null)));
        AddAccelerator(VirtualKey.S, VirtualKeyModifiers.Control, async () =>
        {
            if (!loaded || recovery != null || busy) return;
            if (page == 0) await GuardAsync(SaveDraftAsync);
            else if (page == 2) await GuardAsync(SaveActivationAsync);
        });
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => { GoTo(1); search.Focus(FocusState.Programmatic); });
        AddAccelerator(VirtualKey.P, VirtualKeyModifiers.Control, async () =>
        {
            if (listening) await GuardAsync(() => SessionAsync("pause"));
        });
        Activated += PreviewActivated;
        validateDraft.Tick += async (_, _) =>
        {
            validateDraft.Stop();
            await GuardAsync(ReviewDraftAsync);
        };
        poll.Tick += async (_, _) =>
        {
            if (checking) return;
            checking = true;
            try { await GuardAsync(() => SessionAsync("status")); }
            finally { checking = false; }
        };
        CanClosePreviewAsync = async () =>
        {
            if (busy) return false;
            if (listening) await SessionAsync("stop");
            return !(DraftDirty || ActivationDirty) || await ConfirmAsync("Discard changes?",
                "Unsaved training examples and activation changes will be lost. Desktop listening is off.", "Discard");
        };
        RefreshPages();
    }

    private void BuildShortcutHelp()
    {
        var help = IconButton("\uE765", "Keyboard shortcuts (F1)");
        help.Margin = new(6);
        help.Flyout = new Flyout { Content = new StackPanel { Spacing = 10, Children = {
            Heading("Shortcuts"), Wrap("Ctrl+1–3   Switch pages\nCtrl+N   New gesture\nCtrl+F   Search gestures\nCtrl+P   Pause listening\nCtrl+S   Save gesture or activation\nCtrl+B   Toggle navigation\nCtrl+Alt+J   Worksets and guide") } } };
        Navigation.PaneFooter = help;
        AddAccelerator(VirtualKey.F1, VirtualKeyModifiers.None, () => help.Flyout.ShowAt(help));
    }

    private void RefreshPages()
    {
        foreach (var update in refreshPages) update();
        activation.Visibility = ShowIf(page != 2 && recovery == null);
        startPreview.Visibility = ShowIf(!listening && page != 2 && recovery == null);
        startPreview.IsEnabled = !busy && preview.IsEnabled;
        saveActivation.IsEnabled = revertActivation.IsEnabled = ActivationDirty;
        minimum.Text = $"{threshold.Value:0}%";
    }

    private void SetBusy(bool value)
    {
        busy = value;
        RefreshPages();
    }

    private FrameworkElement Practice()
    {
        AutomationProperties.SetName(score, "Similarity to saved gestures");
        AutomationProperties.SetLiveSetting(result, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        result.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        pad.Cleared += ResetResult;
        pad.Completed += async () => await GuardAsync(CompareAsync);
        testApp.SelectionChanged += async (_, _) =>
        {
            if (!switchingApp && pad.Points.Length > 0) await GuardAsync(CompareAsync);
        };
        var clear = new Button { Content = "Clear" };
        clear.Click += (_, _) => pad.Clear();
        add.Click += (_, _) =>
        {
            if (candidate == null || samples.Count == 6) return;
            samples.Add(candidate);
            pad.Clear();
            ShowExamples();
        };
        var comparison = RustyUi.Inset(new StackPanel
        {
            Spacing = 8, Children = { testApp, score, result, detail }
        });
        var practice = Card(new StackPanel
        {
            Spacing = 10, Children = { pad.View, RustyUi.Toolbar(add, clear),
                Hint("Ring = start. Dot = end. Practice never sends keys."), comparison }
        });
        app.TextChanged += (_, _) => { CheckScope(); QueueReview(); };
        name.TextChanged += (_, _) => QueueReview();
        action.SelectionChanged += (_, _) => QueueReview();
        enabled.Click += (_, _) => QueueReview();
        saveGesture.Click += async (_, _) => await GuardAsync(SaveDraftAsync);
        var choose = new Button { Content = "Choose", Flyout = choices, VerticalAlignment = VerticalAlignment.Bottom };
        var scope = new Grid { ColumnSpacing = 8 };
        scope.ColumnDefinitions.Add(new());
        scope.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        scope.Children.Add(app);
        Grid.SetColumn(choose, 1);
        scope.Children.Add(choose);
        enabled.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetName(choose, "Choose a foreground app");
        var training = RustyUi.Inset(new StackPanel
        {
            Spacing = 6, Children = { Row(Label("Examples"), sampleCount, new Grid()), examples, sampleHint }
        });
        var editor = Card(new StackPanel
        {
            Spacing = 10, Children = {
                Row(draftTitle, enabled, ActionButton("New", () => OpenDraftAsync(null))),
                name, scope, action, Hint("Shortcuts require a supported app and separate permission in Activation."),
                training, validation, RustyUi.Toolbar(saveGesture, ActionButton("Revert", () => OpenDraftAsync(editing, true))) }
        });
        practice.VerticalAlignment = editor.VerticalAlignment = VerticalAlignment.Top;
        var view = new ScrollViewer { Content = RustyUi.Pair(practice, editor, 730, 1.12) };
        view.SizeChanged += (_, e) => pad.View.Height = Math.Clamp(e.NewSize.Height * .52, 226, 490);
        return view;
    }

    private void ResetResult()
    {
        padVersion++;
        candidate = null;
        score.Value = 0;
        score.Visibility = Visibility.Collapsed;
        result.Text = "Draw to compare with saved gestures";
        detail.Text = $"At least 24 pixels across  ·  {savedThreshold}% minimum similarity";
        add.IsEnabled = false;
    }

    private async Task CompareAsync()
    {
        ResetResult();
        int revision = padVersion;
        result.Text = "Comparing…";
        try
        {
            var response = await CallAsync(new { op = "practice", points = pad.Points,
                app = testApp.SelectedIndex > 0 ? testApp.SelectedItem as string : "" });
            if (revision != padVersion) return;
            candidate = response.GetProperty("shape").Deserialize<float[][]>();
            score.Value = response.GetProperty("score").GetInt32();
            score.Visibility = Visibility.Visible;
            result.Text = response.GetProperty("result").GetString();
            detail.Text = response.GetProperty("detail").GetString();
            add.IsEnabled = candidate != null && samples.Count < 6;
        }
        catch (PreviewException e) when (!e.Disconnected)
        {
            if (revision == padVersion) result.Text = e.Message;
        }
    }

    private void ShowExamples()
    {
        sampleCount.Text = $"{samples.Count} / 6";
        sampleHint.Text = samples.Count == 0 ? "Draw on the pad, then choose Add stroke to draft."
            : samples.Count == 6 ? "Draft full. Select an example to remove it."
            : "Add variations of the same gesture. Select an example to remove it.";
        var tiles = new List<FrameworkElement>();
        foreach (var sample in samples)
        {
            string actionName = $"Remove example {tiles.Count + 1} from draft";
            var remove = new Button { Content = PracticePad.Thumbnail(sample, 50), Padding = new(3),
                HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(remove, actionName);
            ToolTipService.SetToolTip(remove, actionName);
            remove.Click += (_, _) => { samples.Remove(sample); ShowExamples(); };
            tiles.Add(remove);
        }
        examples.Child = tiles.Count == 0 ? null : RustyUi.Tiles(tiles, 68, 3);
        examples.Visibility = ShowIf(tiles.Count > 0);
        add.IsEnabled = candidate != null && samples.Count < 6;
        QueueReview();
    }

    private void QueueReview()
    {
        draftVersion++;
        saveGesture.IsEnabled = false;
        validateDraft.Stop();
        validation.Text = "";
        if (!loaded || recovery != null || samples.Count == 0) return;
        validateDraft.Start();
    }

    private async Task ReviewDraftAsync()
    {
        int version = draftVersion;
        var draft = JsonSerializer.SerializeToElement(Draft(), Wire);
        var original = JsonSerializer.SerializeToElement(editing is int i ? bindings[i] : null, Wire);
        try
        {
            var warnings = (await CallAsync(new { op = "review", draft, index = editing, original })).Deserialize<string[]>() ?? [];
            if (version != draftVersion) return;
            validation.Text = string.Join("\n", warnings.Select(w => $"Overlap: {w}"));
            saveGesture.IsEnabled = true;
        }
        catch (PreviewException error) when (!error.Disconnected)
        {
            if (version == draftVersion) validation.Text = error.Message;
        }
    }

    private void CheckScope()
    {
        action.IsEnabled = apps.Contains(app.Text.Trim(), StringComparer.OrdinalIgnoreCase);
        if (!action.IsEnabled && actions.Length > 0) action.SelectedIndex = 0;
    }

    private Binding Draft() => new(name.Text, app.Text, enabled.IsChecked == true,
        action.SelectedIndex >= 0 ? actions[action.SelectedIndex].Id : "Preview", samples.ToArray());

    private async Task OpenDraftAsync(int? index, bool revert = false)
    {
        if (!loaded || recovery != null || busy) return;
        if (!revert && editing == index && index != null) { GoTo(0); return; }
        if (DraftDirty && !await ConfirmAsync("Discard draft?", "Lose unsaved examples and changes?", "Discard")) return;
        FillDraft(index);
        GoTo(0);
    }

    private void FillDraft(int? index)
    {
        editing = index;
        var value = index is int i ? bindings[i] : new Binding("", "", true, "Preview", []);
        draftTitle.Text = index == null ? "New gesture" : "Edit gesture";
        name.Text = value.Name;
        app.Text = value.App;
        CheckScope();
        enabled.IsChecked = value.Enabled;
        action.SelectedIndex = Array.FindIndex(actions, a => a.Id == value.Action);
        samples.Clear();
        samples.AddRange(value.Samples);
        ShowExamples();
        pad.Clear();
        testApp.SelectedIndex = Math.Max(0, testApp.Items.IndexOf(value.App));
        savedDraft = JsonSerializer.Serialize(Draft());
    }

    private async Task SaveDraftAsync()
    {
        if (!loaded || recovery != null || busy) return;
        SetBusy(true);
        try
        {
            var draft = JsonSerializer.SerializeToElement(Draft(), Wire);
            var original = JsonSerializer.SerializeToElement(editing is int i ? bindings[i] : null, Wire);
            var warnings = (await CallAsync(new { op = "review", draft, index = editing, original })).Deserialize<string[]>() ?? [];
            if (warnings.Length != 0 && !await ConfirmAsync("Similar gestures",
                string.Join("\n", warnings) + "\n\nSave this gesture anyway?", "Save")) return;
            var data = await CallAsync(new { op = "save", draft, index = editing, original, accept_overlap = warnings.Length != 0 });
            ReadSettings(data);
            FillDraft(data.GetProperty("index").GetInt32());
            Notify("Gesture saved. Redraw it to test the match. Desktop listening is off.", InfoBarSeverity.Success);
        }
        finally { SetBusy(false); }
    }

    private FrameworkElement Gestures()
    {
        AutomationProperties.SetName(search, "Search saved gestures");
        search.TextChanged += (_, _) => ListGestures();
        var controls = Row(ActionButton("New gesture", () => OpenDraftAsync(null), true), search, ActionButton("Reload", ReloadAsync));
        var filters = new StackPanel { Spacing = 8, Children = { controls, total } };
        var rows = new ScrollViewer { Content = library };
        AutomationProperties.SetName(rows, "Saved gestures");
        var catalog = new Grid { RowSpacing = 10, Children = { filters, rows } };
        catalog.RowDefinitions.Add(new() { Height = GridLength.Auto });
        catalog.RowDefinitions.Add(new());
        Grid.SetRow(rows, 1);
        return catalog;
    }

    private static Grid GestureLine(string name, string scope, string action, string count, string state,
        FrameworkElement? shape = null, Panel? commands = null)
    {
        bool header = shape == null;
        TextBlock Field(string value)
        {
            var cell = RustyUi.Cell(value, muted: header);
            cell.TextWrapping = TextWrapping.Wrap;
            return cell;
        }
        var columns = RustyUi.Cells((Field(name), 2), (Field(scope), 1.8), (Field(action), 2.25),
            (RustyUi.Cell(count, true, header), 1.2), (Field(state), 1.25));
        return Row(shape ?? new Grid { Width = 48 }, columns, commands ?? new Grid { Width = 76 });
    }

    private void ListGestures()
    {
        library.Children.Clear();
        int shown = 0;
        string query = search.Text.Trim();
        foreach (var (binding, i) in bindings.Select((b, i) => (b, i)))
        {
            string scope = binding.App == "" ? "All apps" : binding.App;
            var label = actions.First(a => a.Id == binding.Action).Label;
            if (!$"{binding.Name} {scope} {label}".Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (shown++ == 0)
            {
                var header = RustyUi.Inset(GestureLine("Name", "App", "Action", "Examples", "Status"));
                header.Padding = new(8, 6, 8, 6);
                library.Children.Add(header);
            }
            var edit = IconButton("\uE70F", $"Edit {binding.Name} for {scope}");
            var delete = IconButton("\uE74D", $"Delete {binding.Name} for {scope}…");
            edit.Click += async (_, _) => await GuardAsync(() => OpenDraftAsync(i));
            delete.Click += async (_, _) => await GuardAsync(() => DeleteAsync(i));
            var commands = RustyUi.Toolbar(edit, delete);
            commands.VerticalAlignment = VerticalAlignment.Center;
            var row = GestureLine(binding.Name, scope, label, binding.Samples.Length.ToString(),
                binding.Enabled ? "Enabled" : "Disabled", PracticePad.Thumbnail(binding.Samples[0], 48), commands);
            row.Margin = new(8, 0, 8, 0);
            library.Children.Add(row);
        }
        total.Text = $"{shown} shown  ·  {bindings.Length} of 80 saved  ·  Ctrl+F to search, Ctrl+N for a new gesture";
        if (shown == 0)
            library.Children.Add(bindings.Length == 0
                ? RustyUi.Empty("\uE70F", "No saved gestures", "Draw on the practice pad, add an example and save your first gesture.")
                : RustyUi.Empty("\uE721", "No matching gestures", "Clear the search or try a different name, app or action."));
    }

    private async Task DeleteAsync(int index)
    {
        if (busy) return;
        var binding = bindings[index];
        var warning = editing == index && DraftDirty ? " Unsaved edits to it will also be discarded." : "";
        if (!await ConfirmAsync("Delete gesture?", $"Remove “{binding.Name}” and its saved examples?{warning}", "Delete")) return;
        SetBusy(true);
        try
        {
            var original = JsonSerializer.SerializeToElement(binding, Wire);
            ReadSettings(await CallAsync(new { op = "delete", index, original, confirmed = true }));
            if (editing == index) FillDraft(null);
            else if (editing > index) editing--;
            QueueReview();
            if (pad.Points.Length > 0) await CompareAsync();
            Notify("Gesture removed. Desktop listening is off.");
        }
        finally { SetBusy(false); }
    }

    private FrameworkElement Activation()
    {
        foreach (var item in new[] { "Ctrl", "Shift", "Ctrl + Shift" }) modifier.Items.Add(item);
        button.Items.Add("Middle button");
        button.Items.Add("Right button");
        AutomationProperties.SetName(threshold, "Minimum similarity percent");
        threshold.ValueChanged += (_, _) => RefreshPages();
        modifier.SelectionChanged += (_, _) => RefreshPages();
        button.SelectionChanged += (_, _) => RefreshPages();
        saveActivation.Click += async (_, _) => await GuardAsync(SaveActivationAsync);
        revertActivation.Click += (_, _) => RevertActivation();
        var options = RustyUi.Tiles(new[] { modifier, button }, 146, 2);
        var settings = Card(new StackPanel { Spacing = 10, Children = {
            Heading("Hold to draw in another app"), options,
            Row(Caption("Minimum similarity"), new Grid(), minimum), threshold,
            Hint("Higher values require a closer match. Ties within six points block shortcuts. A qualifying app-specific match wins over an all-apps match in that band."),
            RustyUi.Toolbar(saveActivation, revertActivation) } });
        preview.Click += async (_, _) => await GuardAsync(() => StartAsync(false));
        arm.Click += async (_, _) => await GuardAsync(() => StartAsync(true));
        latest.IsTextSelectionEnabled = review.IsTextSelectionEnabled = true;
        var outcome = RustyUi.Inset(new StackPanel { Spacing = 4, Children = { Caption("Latest result"), latest } });
        var session = Card(new StackPanel { Spacing = 10, Children = {
            Heading("Desktop preview"), Wrap("Focus another app. Hold the modifier, draw with the chosen button, then release the button first. " +
                "Release the modifier early to cancel. That button press is consumed, even for failed matches. Preview never sends keys."),
            preview, outcome,
            Hint("Minimizing leaves the session active. Pause with Ctrl+P here. Stop, save changes or close to remove the listener.") } });
        var permissions = new StackPanel { Spacing = 10, Children = {
            Heading("Optional shortcuts"), Wrap("Only enabled app-specific actions can send keys. Test them in preview first. " +
                "App names alone do not prove identity; only enable this for trusted apps."),
            Caption("Supported apps"), supportedApps } };
        var approvedList = new ScrollViewer { Content = review, MaxHeight = 180 };
        AutomationProperties.SetName(approvedList, "Enabled shortcuts");
        var shortcuts = new StackPanel { Spacing = 10, Children = {
            Label("Enabled shortcuts"), RustyUi.Inset(approvedList),
            Hint("Keep the foreground app steady and release the modifiers within one second of the button. " +
                "Check the shortcuts in that app first; Windows may block them in elevated or protected apps."), arm } };
        return new ScrollViewer { Content = new StackPanel { Spacing = 12, Children = {
            RustyUi.Pair(settings, session, 720), Card(RustyUi.Pair(permissions, shortcuts, 686)) } } };
    }

    private async Task SaveActivationAsync()
    {
        if (busy || !loaded || recovery != null || !ActivationDirty || modifier.SelectedIndex < 0 || button.SelectedIndex < 0) return;
        SetBusy(true);
        try
        {
            var chord = new { modifier = Modifiers[modifier.SelectedIndex], button = Buttons[button.SelectedIndex] };
            ReadSettings(await CallAsync(new { op = "activation", trigger = chord, threshold = (int)threshold.Value }), true);
            if (pad.Points.Length > 0) await CompareAsync();
            else ResetResult();
            QueueReview();
            Notify("Activation saved. Desktop listening is off.", InfoBarSeverity.Success);
        }
        finally { SetBusy(false); }
    }

    private void RevertActivation()
    {
        threshold.Value = savedThreshold;
        modifier.SelectedIndex = Array.IndexOf(Modifiers, savedModifier);
        button.SelectedIndex = Array.IndexOf(Buttons, savedButton);
        RefreshPages();
    }

    private Task EnsureLoadedAsync()
    {
        if (loaded || recovery != null) return Task.CompletedTask;
        if (reading is { IsCompleted: false }) return reading;
        return reading = LoadAsync();
    }

    private async Task ReloadAsync()
    {
        if (busy || ((DraftDirty || ActivationDirty) && !await ConfirmAsync("Reload gestures?",
            "Reloading will discard unsaved changes and pause desktop listening.", "Reload"))) return;
        await LoadAsync();
    }

    private async Task RecoverAsync()
    {
        if (busy || recovery is not JsonElement item || !item.GetProperty("can_reset").GetBoolean()) return;
        if (!await ConfirmAsync("Back up unreadable settings?",
            $"Move this file to a backup in the same folder and start with an empty library? Unsaved changes will be lost.\n\n{item.GetProperty("path")}",
            "Back up and reset")) return;
        await LoadAsync(true);
    }

    private async Task OpenFolderForRepairAsync()
    {
        if (busy || recovery is not JsonElement item) return;
        var path = Path.GetDirectoryName(item.GetProperty("path").GetString());
        if (path == null || !await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path)))
            Notify("Could not open the settings folder.", InfoBarSeverity.Warning);
    }

    private async Task LoadAsync(bool recover = false)
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            var data = await CallAsync(new { op = recover ? "recover" : "load", confirmed = recover });
            if (data.TryGetProperty("recovery", out var problem))
            {
                recovery = problem;
                draftVersion++;
                validateDraft.Stop();
                UpdateSession(data.GetProperty("status"));
                return;
            }
            recovery = null;
            if (!configured)
            {
                apps = data.GetProperty("apps").Deserialize<string[]>() ?? [];
                foreach (string exe in apps) supportedApps.Children.Add(RustyUi.Badge(exe));
                actions = data.GetProperty("actions").Deserialize<Option[]>(Wire) ?? [];
                foreach (var item in actions) action.Items.Add(item.Label);
                foreach (var exe in apps.Prepend(""))
                {
                    var item = new MenuFlyoutItem { Text = exe == "" ? "All apps" : exe };
                    item.Click += (_, _) => app.Text = exe;
                    choices.Items.Add(item);
                }
                configured = true;
            }
            loaded = true;
            ReadSettings(data, true);
            FillDraft(null);
            if (data.TryGetProperty("backup", out var backup))
                Notify($"Empty library ready. Original settings backed up to {backup}.", InfoBarSeverity.Success);
        }
        finally { SetBusy(false); }
    }

    private void ReadSettings(JsonElement data, bool updateActivation = false)
    {
        var settings = data.GetProperty("settings");
        bindings = settings.GetProperty("bindings").Deserialize<Binding[]>(Wire) ?? [];
        if (updateActivation)
        {
            savedThreshold = settings.GetProperty("threshold").GetInt32();
            savedModifier = settings.GetProperty("trigger").GetProperty("modifier").GetString() ?? "";
            savedButton = settings.GetProperty("trigger").GetProperty("button").GetString() ?? "";
            RevertActivation();
        }
        approved = data.GetProperty("approved").Deserialize<string[]>() ?? [];
        review.Text = approved.Length == 0
            ? "No enabled shortcuts. Choose a supported app and an action when editing a gesture."
            : string.Join("\n", approved);
        switchingApp = true;
        string? selected = testApp.SelectedItem as string;
        testApp.Items.Clear();
        testApp.Items.Add("Other app");
        foreach (var exe in bindings.Select(b => b.App).Where(s => s.Length != 0).Distinct().Order()) testApp.Items.Add(exe);
        testApp.SelectedIndex = selected == null ? 0 : Math.Max(0, testApp.Items.IndexOf(selected));
        switchingApp = false;
        ListGestures();
        UpdateSession(data.GetProperty("status"));
    }

    private async Task StartAsync(bool shortcuts)
    {
        if (busy || !loaded || recovery != null || (listening && shortcutsOn == shortcuts)) return;
        if (ActivationDirty || DraftDirty) { Notify("Save or revert your changes before starting a desktop session."); return; }
        var message = $"While this session runs, {trigger} reserves that button in other apps, including while minimized. " +
            "Only movement during the chord is recognized. No stroke history is saved. Pause or Stop turns it off.";
        if (shortcuts) message += "\n\nThis run can send these shortcuts to the foreground app. Release modifiers promptly after the button.\n" +
            string.Join("\n", approved);
        if (!await ConfirmAsync(shortcuts ? "Allow named shortcuts?" : listening ? "Switch to preview only?" : "Start recognition only?",
            message, listening ? "Switch mode" : "Start this session")) return;
        SetBusy(true);
        try
        {
            var mode = shortcuts ? "Shortcuts" : "Preview";
            UpdateSession(await CallAsync(new { op = "start", mode, confirmed = true, approved, focused, host = Environment.ProcessId }));
            await SessionAsync("focus");
        }
        finally { SetBusy(false); }
    }

    private async void PreviewActivated(object sender, WindowActivatedEventArgs args)
    {
        focused = args.WindowActivationState != WindowActivationState.Deactivated;
        if (listening) await GuardAsync(() => SessionAsync("focus"));
    }

    private async Task SessionAsync(string op) => UpdateSession(await CallAsync(new { op, focused }));

    private void UpdateSession(JsonElement data)
    {
        var state = data.GetProperty("state").GetString();
        listening = data.GetProperty("active").GetBoolean();
        shortcutsOn = state == "Shortcuts on";
        trigger = data.GetProperty("trigger").GetString() ?? "";
        sessionState.Text = $"{state}  ·  {trigger}";
        Title = $"Rusty Gesture  ·  {sessionState.Text}";
        preview.Content = startPreview.Content = shortcutsOn ? "Switch to preview…" : state == "Paused" ? "Resume preview…" : "Start preview…";
        preview.IsEnabled = (!listening || shortcutsOn) && bindings.Any(b => b.Enabled);
        arm.IsEnabled = !shortcutsOn && approved.Length != 0;
        pause.Visibility = ShowIf(listening);
        stop.Visibility = ShowIf(listening || state == "Paused");
        string message = data.GetProperty("latest").GetString() ?? "";
        latest.Text = message.Length != 0 ? message : bindings.Any(b => b.Enabled)
            ? "Ready to try a saved gesture. No keys are sent in preview."
            : "Save and enable a gesture to try it outside the practice pad.";
        if (listening && !poll.IsEnabled) poll.Start();
        if (!listening) poll.Stop();
        RefreshPages();
    }

    partial void OnPreviewClosed()
    {
        Activated -= PreviewActivated;
        poll.Stop();
        validateDraft.Stop();
    }
}
