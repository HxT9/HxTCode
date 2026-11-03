using HxTCode.Connections;
using HxTCode.Native;
using HxTCode.Tools;

namespace HxTCode.Ui;

// /settings: a list of sections; Enter opens one, Esc goes back.
internal sealed class SettingsView
{
    private static readonly string[] Sections = ["Endpoint and Model", "Style", "UI", "Notifications", "Auto-compact", "Permissions", "Web search"];
    private static readonly string[] Types = ["OpenAI-compatible"];

    private readonly Tui tui;
    private readonly Settings settings;
    private readonly string path;

    private readonly long root;
    private readonly long list;
    private readonly long endpoint;
    private readonly long type;
    private readonly long url;
    private readonly long apiKey;
    private readonly long model;
    private readonly long buttons;
    private readonly long style;
    private readonly long styles;
    private readonly long styleButtons;
    private readonly long ui;
    private readonly long uiOptions;
    private readonly long uiButtons;
    private readonly long notifications;
    private readonly long notify;
    private readonly long notifyButtons;
    private readonly long notifyAfter;
    private readonly long compact;
    private readonly long compactChoice;
    private readonly long compactButtons;
    // The mode at startup, and Auto mode's judge.
    private readonly long permissions;
    private readonly long modes;
    private readonly long judgeUrl;
    private readonly long judgeModel;
    private readonly long permissionButtons;
    private readonly long web;
    private readonly long searchProviders;
    private readonly long searxngUrl;
    private readonly long webButtons;
    private readonly long hint;

    private IReadOnlyList<string> models = [];
    // Bumped on every reload, so a slow answer for an old URL is ignored.
    private int loadId;

    public bool EndpointOpen { get; private set; }
    // Endpoint, or a section with a choice and Save/Cancel (0 when the list shows).
    private long openSection;
    public bool SectionOpen => EndpointOpen || openSection != 0;

    public event Action? Saved;
    // A style to show: the one picked in the Style section, or the saved one again when it closes.
    public event Action<UiStyle>? StyleShown;
    // A picked style is on screen but not saved.
    private bool previewing;
    private Palette palette = UiStyles.Classic;

    public SettingsView(Tui tui, long parent, Settings settings, string path)
    {
        this.tui = tui;
        this.settings = settings;
        this.path = path;

        root = tui.Panel(parent);
        tui.SetSize(root, 0, 1);

        list = tui.List(root);
        tui.SetBorder(list, true);
        tui.SetTitle(list, "Settings");
        // Grows a row for the filter line while typing.
        tui.SetSize(list, NativeMethods.SizeFit);
        tui.ListFilterable(list, true);
        foreach (string section in Sections)
            tui.ListAdd(list, section);

        endpoint = tui.Panel(root);
        tui.SetBorder(endpoint, true);
        tui.SetTitle(endpoint, "Endpoint and Model");
        tui.SetSize(endpoint, NativeMethods.SizeFit);

        type = tui.Choice(endpoint);
        tui.SetBorder(type, true);
        tui.SetTitle(type, "Type");
        tui.SetSize(type, NativeMethods.SizeFit);
        foreach (string name in Types)
            tui.ChoiceAdd(type, name);

        url = tui.TextBox(endpoint);
        tui.SetBorder(url, true);
        tui.SetTitle(url, "URL (Enter reloads the models)");

        apiKey = tui.TextBox(endpoint);
        tui.SetBorder(apiKey, true);
        tui.SetTitle(apiKey, "API key (empty for local servers; Enter reloads the models)");
        tui.TextBoxHidden(apiKey, true);

        // One row with the pick; Enter opens the list, so long lists don't push Save off the screen.
        model = tui.Choice(endpoint);
        tui.ChoiceDropdown(model, true);
        tui.ChoiceFilterable(model, true);
        tui.SetBorder(model, true);
        tui.SetSize(model, NativeMethods.SizeFit);

        buttons = tui.Buttons(endpoint);
        tui.SetSize(buttons, 1);
        tui.ListAdd(buttons, "Save");
        tui.ListAdd(buttons, "Cancel");

        (style, styles, styleButtons) = ChoiceSection("Style", UiStyles.Labels, multi: false);
        (ui, uiOptions, uiButtons) = ChoiceSection("UI", UiOptions.Names, multi: true);
        long notifySeconds = 0;
        (notifications, notify, notifyButtons) = ChoiceSection("Notifications: when a long answer is done or a question waits",
            NotifyModes.Names, multi: false, panel => {
                notifySeconds = tui.TextBox(panel);
                tui.SetBorder(notifySeconds, true);
                tui.SetTitle(notifySeconds, "Long means more than (seconds)");
            });
        notifyAfter = notifySeconds;
        (compact, compactChoice, compactButtons) = ChoiceSection("Auto-compact", Compaction.ChoiceNames(), multi: false);
        long judgeUrlBox = 0, judgeModelBox = 0;
        (permissions, modes, permissionButtons) = ChoiceSection("Permissions: mode at startup (Shift+Tab changes it while chatting)",
            PermissionModes.Names, multi: false, panel => {
                long note = tui.TextView(panel);
                tui.SetSize(note, NativeMethods.SizeFit);
                tui.SetFocusable(note, false);
                tui.AppendStyled(note, " Auto is experimental: a model judges each request; when it says no, isn't sure or fails, you are asked.", 0xD787FF);
                judgeUrlBox = Field(panel, "Auto judge URL (empty: the chat's endpoint)");
                judgeModelBox = Field(panel, "Auto judge model (empty: the chat's model)");
            });
        (judgeUrl, judgeModel) = (judgeUrlBox, judgeModelBox);
        long box = 0;
        (web, searchProviders, webButtons) = ChoiceSection("Web search", WebOptions.Names, multi: false, panel => {
            box = tui.TextBox(panel);
            tui.SetBorder(box, true);
            tui.SetTitle(box, "SearXNG URL (e.g. http://localhost:8888, with json in search.formats)");
        });
        searxngUrl = box;

        hint = tui.TextView(root);
        tui.SetSize(hint, 1);
        tui.SetFocusable(hint, false);
        SetStyle(palette);

        Show(false);
    }

    private const string Hint = " Enter: open | Tab: next field | Esc: back";

    public void SetStyle(Palette style)
    {
        palette = style;
        tui.SetText(hint, "");
        tui.AppendStyled(hint, Hint, palette.Dim);
    }

    // A framed section: one choice, whatever `more` adds, then Save and Cancel.
    private (long Panel, long Choice, long Buttons) ChoiceSection(string title, string[] names, bool multi, Action<long>? more = null)
    {
        long panel = tui.Panel(root);
        tui.SetBorder(panel, true);
        tui.SetTitle(panel, title);
        tui.SetSize(panel, NativeMethods.SizeFit);

        long choice = tui.Choice(panel, multi);
        tui.SetSize(choice, NativeMethods.SizeFit);
        foreach (string name in names)
            tui.ChoiceAdd(choice, name);
        more?.Invoke(panel);

        long buttons = tui.Buttons(panel);
        tui.SetSize(buttons, 1);
        tui.ListAdd(buttons, "Save");
        tui.ListAdd(buttons, "Cancel");
        tui.SetVisible(panel, false);
        return (panel, choice, buttons);
    }

    // A framed one-line text box.
    private long Field(long parent, string title)
    {
        long box = tui.TextBox(parent);
        tui.SetBorder(box, true);
        tui.SetTitle(box, title);
        tui.SetSize(box, 3);
        return box;
    }

    public void Show(bool visible)
    {
        tui.SetVisible(root, visible);
        EndpointOpen = false;
        if (openSection != 0)
            tui.SetVisible(openSection, false);
        openSection = 0;
        tui.SetVisible(list, true);
        tui.SetVisible(endpoint, false);
        if (visible)
            tui.Focus(list);
        if (previewing) {
            previewing = false;
            StyleShown?.Invoke(settings.Style);
        }
    }

    // True when the event was one of this view's.
    public bool Handle(UiEvent e)
    {
        if (e.Type == EventType.Activate && e.Handle == list) {
            if (e.Index == 0)
                OpenEndpoint();
            else if (e.Index == 1) {
                Open(style, styles);
                tui.ChoiceCheck(styles, UiStyles.Row(settings.Style));
            }
            else if (e.Index == 2) {
                Open(ui, uiOptions);
                for (int i = 0; i < UiOptions.Names.Length; ++i)
                    tui.ChoiceCheck(uiOptions, i, settings.Ui.Get(i));
            }
            else if (e.Index == 3) {
                Open(notifications, notify);
                tui.ChoiceCheck(notify, (int)settings.Ui.Notify);
                tui.SetText(notifyAfter, settings.Ui.NotifyAfterSeconds.ToString());
            }
            else if (e.Index == 4) {
                Open(compact, compactChoice);
                tui.ChoiceCheck(compactChoice, Compaction.Choice(settings.Compact));
            }
            else if (e.Index == 5) {
                Open(permissions, modes);
                tui.ChoiceCheck(modes, (int)settings.Permissions.Mode);
                tui.SetText(judgeUrl, settings.Permissions.JudgeUrl);
                tui.SetText(judgeModel, settings.Permissions.JudgeModel);
            }
            else if (e.Index == 6) {
                Open(web, searchProviders);
                tui.ChoiceCheck(searchProviders, (int)settings.Web.Search);
                tui.SetText(searxngUrl, settings.Web.SearxngUrl);
            }
            return true;
        }
        if (e.Type == EventType.Submit && e.Handle == notifyAfter) {
            // The box empties itself on Enter: put the number back.
            tui.SetText(notifyAfter, e.Text ?? "");
            return true;
        }
        if (e.Type == EventType.Activate && e.Handle == compactButtons) {
            if (e.Index == 0)
                SaveCompact();
            else
                Show(true);
            return true;
        }
        if (e.Type == EventType.Activate && e.Handle == permissionButtons) {
            if (e.Index == 0)
                SavePermissions();
            else
                Show(true);
            return true;
        }
        // Enter in a judge field empties it: put the text back.
        if (e.Type == EventType.Submit && (e.Handle == judgeUrl || e.Handle == judgeModel)) {
            tui.SetText(e.Handle, e.Text ?? "");
            return true;
        }
        if (e.Type == EventType.Activate && e.Handle == webButtons) {
            if (e.Index == 0)
                SaveWeb();
            else
                Show(true);
            return true;
        }
        if (e.Type == EventType.Submit && e.Handle == searxngUrl) {
            // The box empties itself on Enter: put the URL back.
            tui.SetText(searxngUrl, e.Text ?? "");
            return true;
        }
        if (e.Type == EventType.Activate && e.Handle == buttons) {
            if (e.Index == 0)
                Save();
            else
                Show(true);
            return true;
        }
        if (e.Type == EventType.Activate && (e.Handle == styleButtons || e.Handle == uiButtons || e.Handle == notifyButtons)) {
            if (e.Index == 0 && e.Handle == styleButtons)
                SaveStyle();
            else if (e.Index == 0 && e.Handle == uiButtons)
                SaveUi();
            else if (e.Index == 0)
                SaveNotifications();
            else
                Show(true);
            return true;
        }
        if (e.Type == EventType.Select && e.Handle == styles) {
            if (e.Index >= 0 && e.Index < UiStyles.Listed.Length) {
                previewing = true;
                StyleShown?.Invoke(UiStyles.Listed[e.Index].Style);
            }
            return true;
        }
        if (e.Type == EventType.Submit && e.Handle == url) {
            // The box empties itself on Enter: put the URL back and use it.
            tui.SetText(url, e.Text ?? "");
            LoadModels(e.Text ?? "", tui.GetText(apiKey));
            return true;
        }
        if (e.Type == EventType.Submit && e.Handle == apiKey) {
            tui.SetText(apiKey, e.Text ?? "");
            LoadModels(tui.GetText(url), e.Text ?? "");
            return true;
        }
        return false;
    }

    private IOpenAiConnection Current => settings.Connection as IOpenAiConnection ?? new LocalOpenAiConnection();

    private void OpenEndpoint()
    {
        EndpointOpen = true;
        tui.SetVisible(list, false);
        tui.SetVisible(endpoint, true);
        tui.ChoiceCheck(type, 0);
        tui.SetText(url, Current.Url);
        tui.SetText(apiKey, Current.ApiKey);
        models = [];
        FillModels(Current.Model);
        LoadModels(Current.Url, Current.ApiKey);
        tui.Focus(url);
    }

    private void Open(long section, long choice)
    {
        openSection = section;
        tui.SetVisible(list, false);
        tui.SetVisible(section, true);
        tui.Focus(choice);
    }

    private void SaveUi()
    {
        for (int i = 0; i < UiOptions.Names.Length; ++i)
            settings.Ui.Set(i, tui.ChoiceChecked(uiOptions, i));
        Write();
    }

    private void SaveNotifications()
    {
        for (int i = 0; i < NotifyModes.Names.Length; ++i)
            if (tui.ChoiceChecked(notify, i))
                settings.Ui.Notify = (NotifyMode)i;
        settings.Ui.NotifyAfterSeconds = NotifyModes.Seconds(tui.GetText(notifyAfter), settings.Ui.NotifyAfterSeconds);
        Write();
    }

    private void SaveCompact()
    {
        for (int i = 0; i <= Compaction.Percents.Length; ++i)
            if (tui.ChoiceChecked(compactChoice, i))
                Compaction.Choose(settings.Compact, i);
        Write();
    }

    private void SaveStyle()
    {
        for (int i = 0; i < UiStyles.Listed.Length; ++i)
            if (tui.ChoiceChecked(styles, i))
                settings.Style = UiStyles.Listed[i].Style;
        Write();
    }

    private void SavePermissions()
    {
        for (int i = 0; i < PermissionModes.Names.Length; ++i)
            if (tui.ChoiceChecked(modes, i))
                settings.Permissions.Mode = (PermissionMode)i;
        settings.Permissions.JudgeUrl = tui.GetText(judgeUrl).Trim();
        settings.Permissions.JudgeModel = tui.GetText(judgeModel).Trim();
        Write();
    }

    private void SaveWeb()
    {
        for (int i = 0; i < WebOptions.Names.Length; ++i)
            if (tui.ChoiceChecked(searchProviders, i))
                settings.Web.Search = (SearchProvider)i;
        settings.Web.SearxngUrl = tui.GetText(searxngUrl).Trim();
        Write();
        // After Write, so its "saved" doesn't cover this.
        if (settings.Web.Search == SearchProvider.SearXNG && !Uri.TryCreate(settings.Web.SearxngUrl, UriKind.Absolute, out _))
            tui.Toast("Saved, but SearXNG needs a URL like http://localhost:8888: searches fail until it has one", 5000, 0xFF5F5F);
    }

    private void LoadModels(string address, string key)
    {
        int id = ++loadId;
        string keep = ChosenModel();
        tui.SetTitle(model, "Model (loading...)");
        var probe = new LocalOpenAiConnection { Url = address, ApiKey = key.Trim() };
        _ = Task.Run(async () => {
            IReadOnlyList<string> found = [];
            string? error = null;
            try {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                found = await probe.ListModelsAsync(timeout.Token);
            }
            catch (OperationCanceledException) {
                error = "the server didn't answer in time";
            }
            catch (ConnectionException e) {
                error = e.Message;
            }
            tui.Post(() => {
                if (id != loadId || !EndpointOpen)
                    return;
                models = found;
                FillModels(keep);
                if (error != null)
                    tui.Toast($"Models: {error}", 5000, palette.Error);
            });
        });
    }

    private void FillModels(string chosen)
    {
        tui.ChoiceClear(model);
        foreach (string name in models)
            tui.ChoiceAdd(model, name);
        tui.ChoiceSetCustom(model, "Other", "type a model name");
        var (index, custom) = ModelPicker.Place(models, chosen);
        tui.SetText(model, custom);
        tui.ChoiceCheck(model, index);
        tui.SetTitle(model, models.Count > 0 ? $"Model ({models.Count} found)" : "Model (none found, type one)");
    }

    private string ChosenModel()
    {
        int index = -1;
        for (int i = 0; i <= models.Count; ++i)
            if (tui.ChoiceChecked(model, i)) {
                index = i;
                break;
            }
        return ModelPicker.Pick(models, index, tui.GetText(model), Current.Model);
    }

    private void Save()
    {
        string address = tui.GetText(url).Trim();
        if (address.Length == 0)
            address = LocalOpenAiConnection.DefaultUrl;
        settings.Connection = new LocalOpenAiConnection { Url = address, Model = ChosenModel(), ApiKey = tui.GetText(apiKey).Trim() };
        Write();
    }

    private void Write()
    {
        try {
            settings.Save(path);
            tui.Toast("Settings saved", 2000, palette.User);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            tui.Toast($"Couldn't save: {e.Message}", 5000, palette.Error);
        }
        Saved?.Invoke();
        Show(true);
    }
}
