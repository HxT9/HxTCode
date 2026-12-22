using HxTCode.Connections;
using HxTTui;
using HxTCode.Tools;

namespace HxTCode.Ui;

// /settings: a list of sections; Enter opens one, Esc goes back.
internal sealed class SettingsView
{
    private static readonly string[] Sections = ["Endpoint and Model", "Style", "UI", "Notifications", "Auto-compact and tool steps", "Permissions", "Web search"];

    private readonly Tui tui;
    private readonly Settings settings;
    private readonly string path;

    private readonly long root;
    private readonly long list;
    private readonly long endpoint;
    private readonly long type;
    private readonly long url;
    private readonly long apiKey;
    private readonly long login;
    private readonly long model;
    private readonly long thinkingFormat;
    private readonly long buttons;
    private readonly long engine;
    private readonly long engineInfo;
    // The settings table: one row each, the name then a box or (for set values) a dropdown.
    private readonly long optionTable;
    // Under the table: what "(*)" means, when a row has it.
    private readonly long restartNote;
    // The picked model's sampling (sent with every chat): a title, then a table like the settings one.
    private readonly long samplingTitle;
    private readonly long samplingTable;
    private readonly long engineButtons;
    // What the engine buttons do, in order: Restart only shows for a loaded model.
    private List<EngineButton> engineActions = [];

    private enum EngineButton { Reload, Restart, Unload, UnloadAll }
    // The picked model's settings as the engine last said them, and their rows in the table.
    private EngineOptions liveOptions = new(null, []);
    private List<(EngineOption Option, long Row, long Name, long Input)> optionRows = [];
    // The engine's sampling defaults for `samplingModel`, and the sampling rows.
    private System.Text.Json.Nodes.JsonObject samplingDefaults = [];
    private string samplingModel = "";
    private List<(EngineOption Option, long Row, long Name, long Input)> samplingRows = [];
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
    private readonly long steps;
    // The mode at startup, and Auto mode's judge.
    private readonly long permissions;
    private readonly long modes;
    private readonly long judgeUrl;
    private readonly long judgeModel;
    // When the model's commands run in a sandbox, and whether they may use the network there.
    private readonly long sandbox;
    private readonly long sandboxNetwork;
    // Which box (for every project but those set in settings.json), and a container's engine and image.
    private readonly long sandboxKind;
    private readonly long sandboxEngine;
    private readonly long sandboxImage;
    private readonly long sandboxDistro;
    private readonly long permissionButtons;
    private readonly long web;
    private readonly long searchProviders;
    private readonly long searxngUrl;
    private readonly long webButtons;

    private IReadOnlyList<string> models = [];
    // Each endpoint type's URL, key and model while the section is open, and the type on screen.
    private ConnectionDrafts drafts;
    private int shownType;
    // Bumped on every reload, so a slow answer for an old URL is ignored.
    private int loadId;

    public bool EndpointOpen { get; private set; }
    // Endpoint, or a section with a choice and Save/Cancel (0 when the list shows).
    private long openSection;
    public bool SectionOpen => EndpointOpen || openSection != 0;
    // Esc already said there are changes: the next one closes.
    private bool warned;

    public event Action? Saved;
    // A style to show: the one picked in the Style section, or the saved one again when it closes.
    public event Action<UiStyle>? StyleShown;
    // A picked style is on screen but not saved.
    private bool previewing;
    private Palette palette = UiStyles.Dark;

    public SettingsView(Tui tui, long parent, Settings settings, string path)
    {
        this.tui = tui;
        this.settings = settings;
        this.path = path;
        drafts = new ConnectionDrafts(settings);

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
        tui.ChoiceDropdown(type, true);
        tui.SetBorder(type, true);
        tui.SetTitle(type, "Type");
        tui.SetSize(type, NativeMethods.SizeFit);
        foreach (string name in ConnectionDrafts.Names)
            tui.ChoiceAdd(type, name);

        // Only for OpenRouter: gets a key through the browser.
        login = tui.Buttons(endpoint);
        tui.SetSize(login, 1);
        tui.ListAdd(login, "Log in with OpenRouter (opens the browser)");

        url = tui.TextBox(endpoint);
        tui.SetBorder(url, true);
        tui.SetTitle(url, "URL (Enter reloads the models)");
        tui.SetSize(url, NativeMethods.SizeFit);

        apiKey = tui.TextBox(endpoint);
        tui.SetBorder(apiKey, true);
        tui.SetTitle(apiKey, "API key (empty for local servers; Enter reloads the models)");
        tui.TextBoxHidden(apiKey, true);
        tui.SetSize(apiKey, NativeMethods.SizeFit);

        // One row with the pick; Enter opens the list, so long lists don't push Save off the screen.
        model = tui.Choice(endpoint);
        tui.ChoiceDropdown(model, true);
        tui.ChoiceFilterable(model, true);
        tui.SetBorder(model, true);
        tui.SetSize(model, NativeMethods.SizeFit);

        // Only for OpenAI-compatible servers: OpenRouter has one way.
        thinkingFormat = tui.Choice(endpoint);
        tui.ChoiceDropdown(thinkingFormat, true);
        tui.SetBorder(thinkingFormat, true);
        tui.SetTitle(thinkingFormat, "Thinking format: how /thinking tells the server");
        tui.SetSize(thinkingFormat, NativeMethods.SizeFit);
        foreach (string name in Thinking.FormatNames)
            tui.ChoiceAdd(thinkingFormat, name);

        // Only for the HxT Model Engine: the picked model's settings (Save sends them), and unloading.
        engine = tui.Panel(endpoint);
        tui.SetBorder(engine, true);
        tui.SetTitle(engine, "HxT Model Engine: the picked model's settings (Save sends them)");
        tui.SetSize(engine, NativeMethods.SizeFit);
        engineInfo = tui.TextView(engine);
        tui.SetSize(engineInfo, NativeMethods.SizeFit);
        tui.SetFocusable(engineInfo, false);
        optionTable = tui.Panel(engine);
        tui.SetSize(optionTable, NativeMethods.SizeFit);
        restartNote = tui.TextView(engine);
        tui.SetSize(restartNote, NativeMethods.SizeFit);
        tui.SetFocusable(restartNote, false);
        tui.SetVisible(restartNote, false);
        samplingTitle = tui.TextView(engine);
        tui.SetSize(samplingTitle, NativeMethods.SizeFit);
        tui.SetFocusable(samplingTitle, false);
        tui.SetVisible(samplingTitle, false);
        samplingTable = tui.Panel(engine);
        tui.SetSize(samplingTable, NativeMethods.SizeFit);
        tui.SetVisible(samplingTable, false);
        engineButtons = tui.Buttons(engine);
        tui.SetSize(engineButtons, 1);
        ShowEngineButtons(loaded: false, pending: false);

        // Under everything, the engine's settings too.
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
                tui.SetSize(notifySeconds, NativeMethods.SizeFit);
            });
        notifyAfter = notifySeconds;
        long stepsChoice = 0;
        (compact, compactChoice, compactButtons) = ChoiceSection("Auto-compact and tool steps", Compaction.ChoiceNames(), multi: false, panel => {
            long title = tui.TextView(panel);
            tui.SetSize(title, NativeMethods.SizeFit);
            tui.SetFocusable(title, false);
            tui.AppendStyled(title, " Tool steps one prompt may take (then the model is stopped):", 0xD787FF);
            stepsChoice = tui.Choice(panel, false);
            tui.SetSize(stepsChoice, NativeMethods.SizeFit);
            foreach (string name in StepLimits.ChoiceNames())
                tui.ChoiceAdd(stepsChoice, name);
        });
        steps = stepsChoice;
        long judgeUrlBox = 0, judgeModelBox = 0, sandboxChoice = 0, networkChoice = 0, kindChoice = 0, engineBox = 0, imageBox = 0, distroBox = 0;
        (permissions, modes, permissionButtons) = ChoiceSection("Permissions: mode at startup (Shift+Tab changes it while chatting)",
            PermissionModes.Names, multi: false, panel => {
                long note = tui.TextView(panel);
                tui.SetSize(note, NativeMethods.SizeFit);
                tui.SetFocusable(note, false);
                tui.AppendStyled(note, " Auto is experimental: a model judges each request; when it says no, isn't sure or fails, you are asked.", 0xD787FF);
                judgeUrlBox = Field(panel, "Auto judge URL (empty: the chat's endpoint)");
                judgeModelBox = Field(panel, "Auto judge model (empty: the chat's model)");
                long title = tui.TextView(panel);
                tui.SetSize(title, NativeMethods.SizeFit);
                tui.SetFocusable(title, false);
                tui.AppendStyled(title, " Sandbox for the model's commands (they see only the project and the folders you allow):", 0xD787FF);
                sandboxChoice = tui.Choice(panel, false);
                tui.SetSize(sandboxChoice, NativeMethods.SizeFit);
                foreach (string name in SandboxModes.Names)
                    tui.ChoiceAdd(sandboxChoice, name);
                networkChoice = tui.Choice(panel, true);
                tui.SetSize(networkChoice, NativeMethods.SizeFit);
                tui.ChoiceAdd(networkChoice, "Network in the sandbox");
                kindChoice = tui.Choice(panel, false);
                tui.SetSize(kindChoice, NativeMethods.SizeFit);
                foreach (string name in SandboxModes.KindNames)
                    tui.ChoiceAdd(kindChoice, name);
                engineBox = Field(panel, "Container engine (podman, docker or its path)");
                imageBox = Field(panel, "Container image (one project's own: SandboxProjects in settings.json)");
                distroBox = Field(panel, "WSL distro (empty: the first that isn't podman's or docker's)");
            });
        (judgeUrl, judgeModel, sandbox, sandboxNetwork) = (judgeUrlBox, judgeModelBox, sandboxChoice, networkChoice);
        (sandboxKind, sandboxEngine, sandboxImage, sandboxDistro) = (kindChoice, engineBox, imageBox, distroBox);
        long box = 0;
        (web, searchProviders, webButtons) = ChoiceSection("Web search", WebOptions.Names, multi: false, panel => {
            box = tui.TextBox(panel);
            tui.SetBorder(box, true);
            tui.SetTitle(box, "SearXNG URL (e.g. http://localhost:8888, with json in search.formats)");
        });
        searxngUrl = box;

        SetStyle(palette);

        Show(false);
    }

    public void SetStyle(Palette style)
    {
        palette = style;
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
        warned = false;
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
                tui.ChoiceCheck(steps, StepLimits.Choice(settings.ToolSteps));
            }
            else if (e.Index == 5) {
                Open(permissions, modes);
                tui.ChoiceCheck(modes, (int)settings.Permissions.Mode);
                tui.SetText(judgeUrl, settings.Permissions.JudgeUrl);
                tui.SetText(judgeModel, settings.Permissions.JudgeModel);
                tui.ChoiceCheck(sandbox, (int)settings.Permissions.Sandbox);
                tui.ChoiceCheck(sandboxNetwork, 0, settings.Permissions.SandboxNetwork);
                tui.ChoiceCheck(sandboxKind, (int)settings.Permissions.SandboxKind);
                tui.SetText(sandboxEngine, settings.Permissions.SandboxEngine);
                tui.SetText(sandboxImage, settings.Permissions.SandboxImage);
                tui.SetText(sandboxDistro, settings.Permissions.SandboxDistro);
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
        if (e.Type == EventType.Submit && (e.Handle == judgeUrl || e.Handle == judgeModel || e.Handle == sandboxEngine || e.Handle == sandboxImage || e.Handle == sandboxDistro)) {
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
        if (e.Type == EventType.Select && e.Handle == type) {
            PickType(e.Index);
            return true;
        }
        if (e.Type == EventType.Activate && e.Handle == login) {
            LogIn();
            return true;
        }
        if (e.Type == EventType.Activate && e.Handle == engineButtons) {
            EngineAction(e.Index);
            return true;
        }
        if (e.Type == EventType.Submit && optionRows.Concat(samplingRows).Any(r => r.Input == e.Handle)) {
            // The box empties itself on Enter: put the value back.
            tui.SetText(e.Handle, e.Text ?? "");
            return true;
        }
        if (e.Type == EventType.Select && e.Handle == model) {
            if (shownType == ConnectionDrafts.ModelEngine)
                LoadOptions();
            return true;
        }
        if (e.Type == EventType.Submit && e.Handle == apiKey) {
            tui.SetText(apiKey, e.Text ?? "");
            LoadModels(tui.GetText(url), e.Text ?? "");
            return true;
        }
        return false;
    }

    // Esc in a section with changes: the first one puts the focus on Save and says so (true); the next closes.
    public bool HoldOnEscape()
    {
        if (!SectionOpen || warned || !HasChanges())
            return false;
        warned = true;
        FocusSave();
        tui.Toast("Not saved: Enter saves, Esc again closes without saving", 4000, palette.Warning);
        return true;
    }

    // The open section's Save button gets the focus.
    public void FocusSave()
    {
        if (SaveButtons() is not { } save)
            return;
        tui.ListSelect(save, 0);
        tui.Focus(save);
    }

    private long? SaveButtons() =>
        EndpointOpen ? buttons :
        openSection == style ? styleButtons :
        openSection == ui ? uiButtons :
        openSection == notifications ? notifyButtons :
        openSection == compact ? compactButtons :
        openSection == permissions ? permissionButtons :
        openSection == web ? webButtons : null;

    // The first checked row of `choice` (of `count`), or `saved` when none is.
    private int Picked(long choice, int count, int saved)
    {
        for (int i = 0; i < count; ++i)
            if (tui.ChoiceChecked(choice, i))
                return i;
        return saved;
    }

    // True when Save in the open section would change the settings.
    private bool HasChanges()
    {
        if (EndpointOpen) {
            Stash();
            string name = ChosenModel();
            return drafts.Differ(settings, shownType) || TableChanges(name, null) is not { Count: 0 } ||
                SamplingChanges(name, null) is not { Count: 0 };
        }
        if (openSection == style)
            return Picked(styles, UiStyles.Listed.Length, UiStyles.Row(settings.Style)) != UiStyles.Row(settings.Style);
        if (openSection == ui)
            return Enumerable.Range(0, UiOptions.Names.Length).Any(i => tui.ChoiceChecked(uiOptions, i) != settings.Ui.Get(i));
        if (openSection == notifications)
            return Picked(notify, NotifyModes.Names.Length, (int)settings.Ui.Notify) != (int)settings.Ui.Notify ||
                NotifyModes.Seconds(tui.GetText(notifyAfter), settings.Ui.NotifyAfterSeconds) != settings.Ui.NotifyAfterSeconds;
        if (openSection == compact) {
            int saved = Compaction.Choice(settings.Compact), savedSteps = StepLimits.Choice(settings.ToolSteps);
            return Picked(compactChoice, Compaction.Percents.Length + 1, saved) != saved ||
                Picked(steps, StepLimits.Choices.Length, savedSteps) != savedSteps;
        }
        if (openSection == permissions) {
            PermissionOptions saved = settings.Permissions;
            string engineText = tui.GetText(sandboxEngine).Trim(), imageText = tui.GetText(sandboxImage).Trim();
            return Picked(modes, PermissionModes.Names.Length, (int)saved.Mode) != (int)saved.Mode ||
                tui.GetText(judgeUrl).Trim() != saved.JudgeUrl || tui.GetText(judgeModel).Trim() != saved.JudgeModel ||
                Picked(sandbox, SandboxModes.Names.Length, (int)saved.Sandbox) != (int)saved.Sandbox ||
                tui.ChoiceChecked(sandboxNetwork, 0) != saved.SandboxNetwork ||
                Picked(sandboxKind, SandboxModes.KindNames.Length, (int)saved.SandboxKind) != (int)saved.SandboxKind ||
                (engineText.Length > 0 && engineText != saved.SandboxEngine) || (imageText.Length > 0 && imageText != saved.SandboxImage) ||
                tui.GetText(sandboxDistro).Trim() != saved.SandboxDistro;
        }
        if (openSection == web)
            return Picked(searchProviders, WebOptions.Names.Length, (int)settings.Web.Search) != (int)settings.Web.Search ||
                tui.GetText(searxngUrl).Trim() != settings.Web.SearxngUrl;
        return false;
    }

    private void OpenEndpoint()
    {
        EndpointOpen = true;
        warned = false;
        tui.SetVisible(list, false);
        tui.SetVisible(endpoint, true);
        drafts = new ConnectionDrafts(settings);
        shownType = ConnectionDrafts.TypeOf(settings.Connection);
        tui.ChoiceCheck(type, shownType);
        ShowDraft();
        tui.Focus(url);
    }

    // Puts away what's typed for the type on screen and shows the picked one's own URL, key and model.
    private void PickType(int index)
    {
        if (index < 0 || index >= ConnectionDrafts.Names.Length || index == shownType)
            return;
        Stash();
        shownType = index;
        ShowDraft();
    }

    private void Stash()
    {
        LocalOpenAiConnection draft = drafts[shownType];
        draft.Url = tui.GetText(url).Trim();
        draft.ApiKey = tui.GetText(apiKey).Trim();
        draft.Model = ChosenModel();
        for (int i = 0; i < Thinking.FormatNames.Length; ++i)
            if (tui.ChoiceChecked(thinkingFormat, i))
                draft.ThinkingFormat = (ThinkingFormat)i;
    }

    private void ShowDraft()
    {
        LocalOpenAiConnection draft = drafts[shownType];
        tui.SetVisible(login, shownType == ConnectionDrafts.OpenRouter);
        // OpenRouter and the engine have their own way; only a plain server needs to be told.
        tui.SetVisible(thinkingFormat, shownType is not (ConnectionDrafts.OpenRouter or ConnectionDrafts.ModelEngine));
        tui.SetVisible(engine, shownType == ConnectionDrafts.ModelEngine);
        ShowOptions(NoOptions, "");
        ShowSampling("", []);
        tui.ChoiceCheck(thinkingFormat, (int)draft.ThinkingFormat);
        tui.SetText(url, draft.Url);
        tui.SetText(apiKey, draft.ApiKey);
        models = [];
        FillModels(draft.Model);
        LoadModels(draft.Url, draft.ApiKey);
    }

    private bool loggingIn;

    private void LogIn()
    {
        if (loggingIn) {
            tui.Toast("Still waiting for the browser: finish the login there", 4000, palette.Dim);
            return;
        }
        loggingIn = true;
        tui.Toast("Log in and allow HxTCode in the browser (5 minutes)", 6000, palette.User);
        _ = Task.Run(async () => {
            string? key = null, error = null;
            try {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                key = await OpenRouterLogin.LoginAsync(page => {
                    if (!Browser.Open(page))
                        tui.Post(() => tui.Toast($"Open this page to log in: {page}", 60000, palette.User));
                }, cancel: timeout.Token);
            }
            catch (OperationCanceledException) {
                error = "no answer from the browser in 5 minutes";
            }
            catch (Exception e) when (e is ConnectionException or System.Net.HttpListenerException) {
                error = e.Message;
            }
            tui.Post(() => {
                loggingIn = false;
                if (key == null) {
                    tui.Toast($"OpenRouter: {error}", 6000, palette.Error);
                    return;
                }
                if (!EndpointOpen)
                    return;
                if (shownType != ConnectionDrafts.OpenRouter) {
                    drafts[ConnectionDrafts.OpenRouter].ApiKey = key;
                    tui.Toast("Logged in to OpenRouter: its key waits under the OpenRouter type", 5000, palette.User);
                    return;
                }
                tui.SetText(apiKey, key);
                tui.Toast("Logged in to OpenRouter: pick a model and Save to keep the key", 5000, palette.User);
                LoadModels(tui.GetText(url), key);
            });
        });
    }

    private void Open(long section, long choice)
    {
        openSection = section;
        warned = false;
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
        // A number set by hand in settings.json stays unless another one is picked.
        int picked = Picked(steps, StepLimits.Choices.Length, StepLimits.Choice(settings.ToolSteps));
        if (picked != StepLimits.Choice(settings.ToolSteps))
            settings.ToolSteps = StepLimits.Choices[picked];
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
        for (int i = 0; i < SandboxModes.Names.Length; ++i)
            if (tui.ChoiceChecked(sandbox, i))
                settings.Permissions.Sandbox = (SandboxMode)i;
        settings.Permissions.SandboxNetwork = tui.ChoiceChecked(sandboxNetwork, 0);
        for (int i = 0; i < SandboxModes.KindNames.Length; ++i)
            if (tui.ChoiceChecked(sandboxKind, i))
                settings.Permissions.SandboxKind = (SandboxKind)i;
        if (tui.GetText(sandboxEngine).Trim() is { Length: > 0 } engine)
            settings.Permissions.SandboxEngine = engine;
        if (tui.GetText(sandboxImage).Trim() is { Length: > 0 } image)
            settings.Permissions.SandboxImage = image;
        settings.Permissions.SandboxDistro = tui.GetText(sandboxDistro).Trim();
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
                else if (shownType == ConnectionDrafts.ModelEngine)
                    LoadOptions();
            });
        });
    }

    // The engine as typed on screen, saved or not.
    private HxtModelEngineConnection EngineOnScreen() =>
        new() { Url = tui.GetText(url).Trim(), ApiKey = tui.GetText(apiKey).Trim() };

    private static readonly EngineOptions NoOptions = new(null, []);
    // The model the table is for.
    private string optionsModel = "";

    private void ShowOptions(EngineOptions options, string note)
    {
        liveOptions = options;
        IReadOnlyList<EngineOption> shown = options.All;
        if (shown.Count == 0)
            tui.SetText(engineInfo, " " + note);
        else {
            var lines = new List<string>();
            if (options.Loaded == false)
                lines.Add("Not loaded: these are the values it will load with.");
            lines.AddRange(shown.Where(o => o.Description.Length > 0).Select(o => $"{o.Name}: {o.Description}"));
            tui.SetText(engineInfo, " " + string.Join("\n ", lines));
        }
        tui.SetVisible(engineInfo, shown.Count == 0 || tui.GetText(engineInfo).Trim().Length > 0);

        optionRows = FillTable(optionTable, optionRows, shown);
        tui.SetVisible(optionTable, optionRows.Count > 0);
        ShowEngineButtons(options.Loaded == true, options.RestartPending);
        bool restarts = optionRows.Any(r => r.Option.NeedsRestart);
        tui.SetVisible(restartNote, restarts);
        if (restarts) {
            tui.SetText(restartNote, "");
            tui.AppendStyled(restartNote, " (*) ", palette.Warning);
            tui.AppendStyled(restartNote, "Needs a restart: a loaded model takes the new value only when it loads again" +
                (optionRows.Any(r => r.Option.RestartAbove is not null) ? " (max_draft: only to go higher)." : "."), palette.Dim);
        }
    }

    // `model`'s sampling: the engine's `defaults`, with ours on top (an empty box goes back to the default).
    private void ShowSampling(string model, System.Text.Json.Nodes.JsonObject defaults)
    {
        samplingModel = model;
        samplingDefaults = defaults;
        var engineDraft = (HxtModelEngineConnection)drafts[ConnectionDrafts.ModelEngine];
        samplingRows = FillTable(samplingTable, samplingRows,
            HxtModelEngineConnection.SamplingOptions(defaults, engineDraft.Sampling(model)));
        tui.SetVisible(samplingTable, samplingRows.Count > 0);
        tui.SetVisible(samplingTitle, samplingRows.Count > 0);
        tui.SetText(samplingTitle, "");
        tui.AppendStyled(samplingTitle, " Sampling", palette.Text, 1);
        tui.AppendStyled(samplingTitle, ": sent with every chat when not the default (empty box: the default)", palette.Dim);
    }

    // Puts `shown` in `table`. The same settings as before keep their rows (and the focus): only the values change.
    private List<(EngineOption Option, long Row, long Name, long Input)> FillTable(long table,
        List<(EngineOption Option, long Row, long Name, long Input)> rows, IReadOnlyList<EngineOption> shown)
    {
        bool same = shown.Count == rows.Count &&
            shown.Zip(rows).All(p => p.First.Name == p.Second.Option.Name && SamePicks(p.First.Picks, p.Second.Option.Picks) &&
                p.First.DefaultText == p.Second.Option.DefaultText && p.First.NeedsRestart == p.Second.Option.NeedsRestart &&
                NameColumn(p.First).Length <= NameColumn(p.Second.Option).Length);
        if (!same) {
            foreach (var row in rows)
                tui.Destroy(row.Row);
            int width = shown.Count == 0 ? 0 : shown.Max(o => NameColumn(o).Length) + 2;
            rows = [.. shown.Select(o => OptionRow(table, o, width))];
        }
        else
            rows = [.. shown.Zip(rows).Select(p => (p.First, p.Second.Row, p.Second.Name, p.Second.Input))];
        foreach (var (option, _, name, input) in rows) {
            // A value other than the default stands out.
            tui.SetText(name, "");
            tui.AppendStyled(name, option.NeedsRestart ? "*" : " ", palette.Warning);
            tui.AppendStyled(name, option.Name, option.Changed ? palette.Warning : palette.Text, option.Changed ? 1 : 0);
            if (option.DefaultText is { } fallback)
                tui.AppendStyled(name, $" (default {fallback})", palette.Dim);
            if (option.RunningText is { } running)
                tui.AppendStyled(name, $" (running {running})", palette.Warning);
            if (option.Picks is { } picks) {
                int index = picks.ToList().IndexOf(option.Text);
                for (int i = 0; i < picks.Count; ++i)
                    tui.ChoiceCheck(input, i, i == index);
            }
            else
                tui.SetText(input, option.Text);
        }
        return rows;
    }

    private static bool SamePicks(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is null ? b is null : b is not null && a.SequenceEqual(b);

    // What the name column says: the name, and the default when there is one.
    private static string NameColumn(EngineOption option) =>
        " " + option.Name + (option.DefaultText is { } fallback ? $" (default {fallback})" : "") +
        (option.RunningText is { } running ? $" (running {running})" : "");

    // A table row: the setting's name, then a box to type in or a dropdown of what it takes (its default marked).
    private (EngineOption, long, long, long) OptionRow(long table, EngineOption option, int nameWidth)
    {
        long row = tui.Panel(table, row: true);
        tui.SetSize(row, NativeMethods.SizeFit);
        long name = tui.TextView(row);
        tui.SetSize(name, nameWidth);
        tui.SetFocusable(name, false);
        long input;
        if (option.Picks is { } picks) {
            input = tui.Choice(row);
            tui.ChoiceDropdown(input, true);
            foreach (string pick in picks)
                tui.ChoiceAdd(input, pick == option.DefaultText ? pick + " (default)" : pick);
        }
        else
            input = tui.TextBox(row);
        tui.SetSize(input, 0, 1);
        return (option, row, name, input);
    }

    // What each row holds now.
    private Dictionary<string, string> TypedOptions(List<(EngineOption Option, long Row, long Name, long Input)> rows) =>
        rows.ToDictionary(r => r.Option.Name, r => r.Option.Picks is { } picks
            ? Enumerable.Range(0, picks.Count).Where(i => tui.ChoiceChecked(r.Input, i)).Select(i => picks[i]).FirstOrDefault() ?? ""
            : tui.GetText(r.Input));

    // Asks the engine for the picked model's options.
    private void LoadOptions()
    {
        string name = ChosenModel();
        if (name.Length == 0) {
            ShowOptions(NoOptions, "Pick a model to see its options.");
            ShowSampling("", []);
            return;
        }
        int id = loadId;
        // The same model's table stays while it loads, so a reload keeps the focus where it was.
        if (name != optionsModel || optionRows.Count == 0)
            ShowOptions(NoOptions, "Loading the options...");
        optionsModel = name;
        EngineCall(async (probe, cancel) => await probe.OptionsAsync(name, cancel), options => {
            if (id == loadId && name == ChosenModel())
                ShowOptions(options, "The engine sent no options.");
        }, "Options");
        if (name != samplingModel)
            ShowSampling(name, []);
        EngineCall(async (probe, cancel) => {
            try {
                return await probe.SamplingAsync(name, cancel);
            }
            catch (ConnectionException) {
                // An engine without /sampling: no table.
                return new System.Text.Json.Nodes.JsonObject();
            }
        }, defaults => {
            if (id == loadId && name == ChosenModel())
                ShowSampling(name, defaults);
        }, "Sampling");
    }

    // Reload settings, (for a loaded model) Restart it, Unload it, Unload all models. A restart waiting
    // for settings says so.
    private void ShowEngineButtons(bool loaded, bool pending)
    {
        engineActions = [EngineButton.Reload, .. loaded ? [EngineButton.Restart] : Array.Empty<EngineButton>(),
            EngineButton.Unload, EngineButton.UnloadAll];
        tui.ListClear(engineButtons);
        foreach (EngineButton action in engineActions)
            tui.ListAdd(engineButtons, action switch {
                EngineButton.Reload => "Reload settings",
                EngineButton.Restart => pending ? "Restart this model (settings waiting)" : "Restart this model",
                EngineButton.Unload => "Unload this model",
                _ => "Unload all models",
            });
    }

    private void EngineAction(int index)
    {
        if (index < 0 || index >= engineActions.Count)
            return;
        EngineButton action = engineActions[index];
        string name = ChosenModel();
        if (action != EngineButton.UnloadAll && name.Length == 0) {
            tui.Toast("Pick a model first", 3000, palette.Dim);
            return;
        }
        if (action == EngineButton.Reload)
            LoadOptions();
        else if (action == EngineButton.Restart) {
            // What the table changed goes first, so the new load takes it; it's kept as Save would keep it.
            if (TableChanges(name, "Not restarted") is not { } changes)
                return;
            if (changes.Count > 0)
                KeepSaved(name, changes);
            tui.Toast($"Restarting {name}...", 3000, palette.Dim);
            // Loading takes a while.
            EngineCall(async (probe, cancel) => {
                await probe.RestartAsync(name, changes, cancel);
                return true;
            }, _ => {
                tui.Toast($"Restarted {name}", 3000, palette.User);
                LoadOptions();
            }, "Restart", TimeSpan.FromMinutes(10));
        }
        else if (action == EngineButton.Unload)
            EngineCall(async (probe, cancel) => {
                await probe.UnloadAsync(name, cancel);
                return true;
            }, _ => {
                tui.Toast($"Unloaded {name}", 3000, palette.User);
                LoadOptions();
            }, "Unload");
        else
            EngineCall(async (probe, cancel) => {
                await probe.UnloadAllAsync(cancel);
                return true;
            }, _ => {
                tui.Toast("Unloaded all models", 3000, palette.User);
                LoadOptions();
            }, "Unload");
    }

    // Keeps engine settings for `model` on screen and in the saved engine connection(s) with this URL, and saves.
    private void KeepSaved(string model, System.Text.Json.Nodes.JsonObject changes)
    {
        string engineUrl = tui.GetText(url).Trim();
        ((HxtModelEngineConnection)drafts[ConnectionDrafts.ModelEngine]).Remember(model, changes);
        foreach (IConnection saved in settings.OtherConnections.Append(settings.Connection))
            if (saved is HxtModelEngineConnection engine && engine.Url == engineUrl)
                engine.Remember(model, changes);
        try {
            settings.Save(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            tui.Toast($"Couldn't save: {e.Message}", 5000, palette.Error);
        }
    }

    // Runs `call` on the engine off the UI thread; `done` gets its answer back on it, errors become a toast.
    private void EngineCall<T>(Func<HxtModelEngineConnection, CancellationToken, Task<T>> call, Action<T> done, string what,
        TimeSpan? wait = null)
    {
        HxtModelEngineConnection probe = EngineOnScreen();
        _ = Task.Run(async () => {
            T? answer = default;
            string? error = null;
            try {
                using var timeout = new CancellationTokenSource(wait ?? TimeSpan.FromSeconds(30));
                answer = await call(probe, timeout.Token);
            }
            catch (OperationCanceledException) {
                error = "the engine didn't answer in time";
            }
            catch (ConnectionException e) {
                error = e.Message;
            }
            tui.Post(() => {
                if (error != null)
                    tui.Toast($"{what}: {error}", 5000, palette.Error);
                else if (EndpointOpen && shownType == ConnectionDrafts.ModelEngine)
                    done(answer!);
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
        return ModelPicker.Pick(models, index, tui.GetText(model), drafts[shownType].Model);
    }

    private void Save()
    {
        Stash();
        if (drafts[shownType].Url.Length == 0)
            drafts[shownType].Url = ConnectionDrafts.Fresh(shownType).Url;
        if (!KeepEngineOptions())
            return;
        drafts.Keep(settings, shownType);
        Write();
    }

    // The engine's settings changed in the table: kept with the connection (sent again before each load)
    // and sent to the engine now. False, with nothing saved, when a value isn't one the setting takes.
    private bool KeepEngineOptions()
    {
        string name = ChosenModel();
        if (TableChanges(name, "Not saved") is not { } changes || SamplingChanges(name) is not { } sampling)
            return false;
        if (sampling.Count > 0)
            ((HxtModelEngineConnection)drafts[ConnectionDrafts.ModelEngine]).KeepSampling(name, sampling, samplingDefaults);
        if (changes.Count == 0)
            return true;
        ((HxtModelEngineConnection)drafts[ConnectionDrafts.ModelEngine]).Remember(name, changes);
        EngineCall(async (probe, cancel) => {
            await probe.SetOptionsAsync(name, changes, cancel);
            return true;
        }, _ => LoadOptions(), "Model settings");
        return true;
    }

    // What the table changes for `name`; empty when it shows another model or nothing. Null (with a toast
    // starting with `refused`) when a value isn't one its setting takes.
    private System.Text.Json.Nodes.JsonObject? TableChanges(string name, string? refused)
    {
        if (shownType != ConnectionDrafts.ModelEngine || name.Length == 0 || name != optionsModel || optionRows.Count == 0)
            return [];
        var problems = new List<string>();
        var changes = HxtModelEngineConnection.Changes(liveOptions.All, TypedOptions(optionRows), problems);
        if (problems.Count == 0)
            return changes;
        if (refused != null)
            tui.Toast($"{refused}. " + string.Join("; ", problems), 6000, palette.Error);
        return null;
    }

    // What the sampling table changes for `name` (an empty box: the default); null, with a toast, for a
    // value it doesn't take (no toast when `refused` is null).
    private System.Text.Json.Nodes.JsonObject? SamplingChanges(string name, string? refused = "Not saved")
    {
        if (shownType != ConnectionDrafts.ModelEngine || name.Length == 0 || name != samplingModel || samplingRows.Count == 0)
            return [];
        var typed = TypedOptions(samplingRows);
        foreach (var (option, _, _, _) in samplingRows)
            if (typed[option.Name].Trim().Length == 0)
                typed[option.Name] = option.DefaultText ?? "";
        var problems = new List<string>();
        var changes = HxtModelEngineConnection.Changes([.. samplingRows.Select(r => r.Option)], typed, problems);
        if (problems.Count == 0)
            return changes;
        if (refused != null)
            tui.Toast($"{refused}. " + string.Join("; ", problems), 6000, palette.Error);
        return null;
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
