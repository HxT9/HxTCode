using HxTCode.Connections;
using HxTCode.Native;

namespace HxTCode.Ui;

// /settings: a list of sections; Enter opens one, Esc goes back.
internal sealed class SettingsView
{
    private static readonly string[] Sections = ["Endpoint", "Style"];
    private static readonly string[] Types = ["OpenAI-compatible"];

    private readonly Tui tui;
    private readonly Settings settings;
    private readonly string path;

    private readonly long root;
    private readonly long list;
    private readonly long endpoint;
    private readonly long type;
    private readonly long url;
    private readonly long model;
    private readonly long buttons;
    private readonly long style;
    private readonly long styles;
    private readonly long styleButtons;
    private readonly long hint;

    private IReadOnlyList<string> models = [];
    // Bumped on every reload, so a slow answer for an old URL is ignored.
    private int loadId;

    public bool EndpointOpen { get; private set; }
    public bool SectionOpen => EndpointOpen || StyleOpen;
    private bool StyleOpen { get; set; }

    public event Action? Saved;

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
        tui.SetTitle(endpoint, "Endpoint");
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

        style = tui.Panel(root);
        tui.SetBorder(style, true);
        tui.SetTitle(style, "Style");
        tui.SetSize(style, NativeMethods.SizeFit);

        styles = tui.Choice(style);
        tui.SetSize(styles, NativeMethods.SizeFit);
        foreach (string name in UiStyles.Names)
            tui.ChoiceAdd(styles, name);

        styleButtons = tui.Buttons(style);
        tui.SetSize(styleButtons, 1);
        tui.ListAdd(styleButtons, "Save");
        tui.ListAdd(styleButtons, "Cancel");

        hint = tui.TextView(root);
        tui.SetSize(hint, 1);
        tui.SetFocusable(hint, false);
        tui.AppendStyled(hint, " Enter: open | Tab: next field | Esc: back", 0x808080);

        Show(false);
    }

    public void Show(bool visible)
    {
        tui.SetVisible(root, visible);
        EndpointOpen = false;
        StyleOpen = false;
        tui.SetVisible(list, true);
        tui.SetVisible(endpoint, false);
        tui.SetVisible(style, false);
        if (visible)
            tui.Focus(list);
    }

    // True when the event was one of this view's.
    public bool Handle(UiEvent e)
    {
        if (e.Type == EventType.Activate && e.Handle == list) {
            if (e.Index == 0)
                OpenEndpoint();
            else if (e.Index == 1)
                OpenStyle();
            return true;
        }
        if (e.Type == EventType.Activate && e.Handle == buttons) {
            if (e.Index == 0)
                Save();
            else
                Show(true);
            return true;
        }
        if (e.Type == EventType.Activate && e.Handle == styleButtons) {
            if (e.Index == 0)
                SaveStyle();
            else
                Show(true);
            return true;
        }
        if (e.Type == EventType.Submit && e.Handle == url) {
            // The box empties itself on Enter: put the URL back and use it.
            tui.SetText(url, e.Text ?? "");
            LoadModels(e.Text ?? "");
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
        models = [];
        FillModels(Current.Model);
        LoadModels(Current.Url);
        tui.Focus(url);
    }

    private void OpenStyle()
    {
        StyleOpen = true;
        tui.SetVisible(list, false);
        tui.SetVisible(style, true);
        tui.ChoiceCheck(styles, (int)settings.Style);
        tui.Focus(styles);
    }

    private void SaveStyle()
    {
        for (int i = 0; i < UiStyles.Names.Length; ++i)
            if (tui.ChoiceChecked(styles, i))
                settings.Style = (UiStyle)i;
        Write();
    }

    private void LoadModels(string address)
    {
        int id = ++loadId;
        string keep = ChosenModel();
        tui.SetTitle(model, "Model (loading...)");
        var probe = new LocalOpenAiConnection { Url = address };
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
                    tui.Toast($"Models: {error}", 5000, 0xFF5F5F);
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
        settings.Connection = new LocalOpenAiConnection { Url = address, Model = ChosenModel() };
        Write();
    }

    private void Write()
    {
        try {
            settings.Save(path);
            tui.Toast("Settings saved", 2000, 0x87D787);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            tui.Toast($"Couldn't save: {e.Message}", 5000, 0xFF5F5F);
        }
        Saved?.Invoke();
        Show(true);
    }
}
