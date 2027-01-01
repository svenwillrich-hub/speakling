using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Speakling;

/// <summary>Einstellungen. Jede Änderung gilt sofort, einen Speichern-Knopf gibt es nicht.</summary>
public partial class SettingsWindow : Window
{
    readonly Settings settings;
    readonly Api api;
    readonly Keyboard keyboard;
    bool filling = true;
    Button capturing;

    public event Action ShortcutsChanged, OpenHistory;

    internal SettingsWindow(Settings settings, Api api, Keyboard keyboard)
    {
        this.settings = settings;
        this.api = api;
        this.keyboard = keyboard;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Server.Text = settings.Server;
        UserName.Text = settings.Name;
        Behaviors.SelectedIndex = (int)settings.Behavior;
        PasteOn.IsChecked = settings.Paste;
        PolishOn.IsChecked = settings.Polish;
        ShowDetails();
        HoverOn.IsChecked = settings.Hover;
        LiveOn.IsChecked = settings.Live;
        SystemOn.IsChecked = settings.NotesSystemAudio;
        MicOn.IsChecked = settings.NotesMicrophone;
        AutostartOn.IsChecked = settings.Autostart;
        ShowKeys();
        ShowAccount();
        Loaded += async (_, _) =>
        {
            await FillMicrophones();
            filling = false;
            if (!api.SignedIn) (Server.Text == "" ? Server : UserName.Text == "" ? UserName : (UIElement)Password).Focus();
        };
        Deactivated += (_, _) => { if (capturing != null) { keyboard.Capture(null); capturing = null; ShowKeys(); } };
    }

    /// <summary>Ein Klick auf die Anzeige schaltet dieselbe Einstellung um.</summary>
    public void ShowDetails() => DetailsOn.IsChecked = settings.Details;

    async Task FillMicrophones()
    {
        Mics.Items.Add(new ComboBoxItem { Content = "Standard von Windows", Tag = "" });
        Mics.SelectedIndex = 0;
        try
        {
            foreach (var (id, name) in await Task.Run(Recorder.Microphones))
            {
                Mics.Items.Add(new ComboBoxItem { Content = name, Tag = id });
                if (id == settings.Microphone) Mics.SelectedIndex = Mics.Items.Count - 1;
            }
        }
        catch (Exception e) { Log.Write("Mikrofone: " + e.Message); }
        if (settings.Microphone == "" || Mics.SelectedIndex > 0) return;
        Mics.Items.Add(new ComboBoxItem { Content = "Nicht angeschlossen", Tag = settings.Microphone }); // die Wahl bleibt erhalten
        Mics.SelectedIndex = Mics.Items.Count - 1;
    }

    public void ShowAccount()
    {
        SignIn.Visibility = api.SignedIn ? Visibility.Collapsed : Visibility.Visible;
        SignedIn.Visibility = api.SignedIn ? Visibility.Visible : Visibility.Collapsed;
        Who.Text = "Angemeldet als " + settings.Name;
        Where.Text = settings.Server.Replace("https://", "");
    }

    async void OnLogin(object sender, RoutedEventArgs e)
    {
        LoginError.Text = "";
        if (UserName.Text.Trim() == "" || Password.Password == "" || Server.Text.Trim() == "") { LoginError.Text = "Bitte alle drei Felder ausfüllen."; return; }
        LoginButton.IsEnabled = false;
        try
        {
            await api.Login(Server.Text, UserName.Text, Password.Password);
            Password.Clear();
            ShowAccount();
        }
        catch (ApiException x) { LoginError.Text = x.Message; }
        finally { LoginButton.IsEnabled = true; }
    }

    void OnLogout(object sender, RoutedEventArgs e) { api.Logout(); ShowAccount(); Password.Focus(); }
    void OnOpen(object sender, RoutedEventArgs e) => OpenHistory?.Invoke();

    void OnChanged(object sender, RoutedEventArgs e)
    {
        if (filling) return;
        settings.Behavior = (Behavior)Behaviors.SelectedIndex;
        settings.Paste = PasteOn.IsChecked == true;
        settings.Polish = PolishOn.IsChecked == true;
        settings.Details = DetailsOn.IsChecked == true;
        settings.Hover = HoverOn.IsChecked == true;
        // Eine der beiden Quellen braucht es
        if (MicOn.IsChecked != true && SystemOn.IsChecked != true) (sender == MicOn ? SystemOn : MicOn).IsChecked = true;
        settings.Live = LiveOn.IsChecked == true;
        settings.NotesSystemAudio = SystemOn.IsChecked == true;
        settings.NotesMicrophone = MicOn.IsChecked == true;
        settings.Microphone = (Mics.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        if (sender == AutostartOn) settings.Autostart = AutostartOn.IsChecked == true;
        settings.Save();
    }

    void ShowKeys()
    {
        DictationKeys.Content = Shortcut.Parse(settings.DictationKeys, "Ctrl+Win").Display;
        NotesKeys.Content = Shortcut.Parse(settings.NotesKeys, "Win+Alt+M").Display;
    }

    void OnKeys(object sender, RoutedEventArgs e)
    {
        ShowKeys();
        capturing = (Button)sender;
        capturing.Content = "Jetzt drücken, Esc bricht ab";
        var dictation = capturing == DictationKeys;
        keyboard.Capture(s => Dispatcher.BeginInvoke(new Action(() => Captured(s, dictation))));
    }

    async void Captured(Shortcut s, bool dictation)
    {
        var button = capturing;
        capturing = null;
        var other = dictation ? Shortcut.Parse(settings.NotesKeys, "Win+Alt+M") : Shortcut.Parse(settings.DictationKeys, "Ctrl+Win");
        var problem = s == null ? null : !s.Usable ? "Braucht Strg, Alt oder Windows" : s.Same(other) ? "Ist schon vergeben" : null;
        if (s != null && problem == null)
        {
            if (dictation) settings.DictationKeys = s.ToString(); else settings.NotesKeys = s.ToString();
            settings.Save();
            ShortcutsChanged?.Invoke();
        }
        if (problem != null && button != null) { button.Content = problem; await Task.Delay(1800); }
        if (capturing == null) ShowKeys();
    }
}
