using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.App.Services.Phone;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.Phone;

namespace ScriptManager.App.ViewModels;

public sealed record PairedPhoneItem(string Id, string Name, string AddedText);

/// <summary>The phone card on the settings page: the switch, the address and code to type on a phone, and the paired phones.</summary>
public sealed partial class PhoneAccessViewModel : ViewModelBase
{
    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;
    private readonly PhonePairing _pairing;
    private readonly PhoneAccessService _service;
    private readonly DispatcherTimer _codeTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public PhoneAccessViewModel(StateStoreService stateStore, AppState appState, PhonePairing pairing, PhoneAccessService service)
    {
        _stateStore = stateStore;
        _appState = appState;
        _pairing = pairing;
        _service = service;
        _enabled = appState.PhoneAccess.Enabled;
        _service.Changed += () => Dispatcher.UIThread.Post(ShowStatus);
        _codeTimer.Tick += (_, _) => ShowCode();
        ShowStatus();
        ShowPhones();
    }

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _isListening;
    [ObservableProperty] private string _address = string.Empty;
    [ObservableProperty] private string _installHint = string.Empty;

    /// <summary>What to open in a browser to do without the app; empty when nothing would answer there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWebAddress))]
    private string _webAddress = string.Empty;

    public bool HasWebAddress => WebAddress.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCode))]
    [NotifyPropertyChangedFor(nameof(AddPhoneText))]
    private string _code = string.Empty;

    [ObservableProperty] private string _codeHint = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPhones))]
    private IReadOnlyList<PairedPhoneItem> _phones = [];

    public bool HasCode => Code.Length > 0;
    public bool HasPhones => Phones.Count > 0;
    public string AddPhoneText => Loc.Get(HasCode ? "Phone_NewCode" : "Phone_Add");

    /// <summary>Where the phone app comes from, short enough to type on a phone.</summary>
    public string AppSite { get; } = PhoneApp.Site["https://".Length..];

    /// <summary>Asks before a phone is removed. Set by the main view model.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmHandler { get; set; }

    public void Start() => _ = _service.StartAsync();

    public async Task StopAsync()
    {
        _codeTimer.Stop();
        await _service.DisposeAsync().ConfigureAwait(false);
    }

    async partial void OnEnabledChanged(bool value)
    {
        _appState.PhoneAccess.Enabled = value;
        if (!value) _pairing.ForgetCode();
        await _stateStore.SaveAsync(_appState);
        await _service.ApplyAsync();
        // The first thing anybody does after switching this on is to connect a phone.
        if (value && !HasPhones) Dispatcher.UIThread.Post(AddPhone);
        else Dispatcher.UIThread.Post(ShowCode);
    }

    [RelayCommand]
    private void AddPhone()
    {
        _pairing.NewCode();
        _codeTimer.Start();
        ShowCode();
    }

    [RelayCommand]
    private void OpenAppSite() => Open(PhoneApp.Site);

    [RelayCommand]
    private void OpenWebAddress() => Open(WebAddress);

    private void Open(string address)
    {
        try
        {
            BrowserLauncher.OpenUrl(address);
        }
        catch (Exception)
        {
            StatusText = Loc.Format("About_LinkFailed", address);
        }
    }

    [RelayCommand]
    private async Task RemovePhoneAsync(PairedPhoneItem? phone)
    {
        if (phone is null) return;
        if (ConfirmHandler is not null && !await ConfirmHandler(Loc.Get("Phone_RemoveTitle"),
                Loc.Format("Phone_RemoveMessage", phone.Name), Loc.Get("Custom_Remove"))) return;
        if (!_pairing.Remove(phone.Id)) return;
        ShowPhones();
        await _stateStore.SaveAsync(_appState);
    }

    /// <summary>Called on any thread when a phone has typed the right code.</summary>
    public void PhonePaired(PairedPhone phone) => Dispatcher.UIThread.Post(async () =>
    {
        ShowCode();
        ShowPhones();
        StatusText = Loc.Format("Phone_Connected", NameOf(phone));
        await _stateStore.SaveAsync(_appState);
    });

    /// <summary>Called on any thread when a phone has let go of this PC.</summary>
    public void PhoneLeft(PairedPhone phone) => Dispatcher.UIThread.Post(async () =>
    {
        ShowPhones();
        await _stateStore.SaveAsync(_appState);
    });

    public void RefreshLocalization()
    {
        ShowStatus();
        ShowPhones();
        ShowCode();
        OnPropertyChanged(nameof(AddPhoneText));
    }

    private void ShowStatus()
    {
        IsListening = _service.Status == PhoneAccessStatus.Listening;
        Address = _service.Address?.ToString() ?? string.Empty;
        var place = $"{Address}:{_appState.PhoneAccess.Port}";
        WebAddress = IsListening && PhoneWeb.Came ? $"http://{place}" : string.Empty;
        InstallHint = IsListening && !PhoneWeb.Came ? Loc.Format("Phone_InstallHint", place) : string.Empty;
        StatusText = _service.Status switch
        {
            PhoneAccessStatus.Listening => Loc.Get("Phone_Listening"),
            PhoneAccessStatus.NoTailscale => Loc.Get("Phone_NoTailscale"),
            PhoneAccessStatus.PortInUse => Loc.Format("Phone_PortInUse", _appState.PhoneAccess.Port),
            PhoneAccessStatus.Failed => Loc.Format("Phone_Failed", _service.Error),
            _ => string.Empty
        };
    }

    private void ShowCode()
    {
        if (_pairing.CurrentCode is not var (code, left))
        {
            _codeTimer.Stop();
            Code = CodeHint = string.Empty;
            return;
        }
        Code = $"{code[..3]} {code[3..]}";
        CodeHint = Loc.Format("Phone_CodeHint", $"{(int)left.TotalMinutes}:{left.Seconds:00}");
    }

    private void ShowPhones() => Phones = _appState.PhoneAccess.Phones
        .Select(p => new PairedPhoneItem(p.Id, NameOf(p), Loc.Format("Phone_AddedOn", p.AddedAt.ToLocalTime().ToString("yyyy-MM-dd")))).ToList();

    private static string NameOf(PairedPhone phone) => phone.Name.Length > 0 ? phone.Name : Loc.Get("Phone_Unnamed");
}
