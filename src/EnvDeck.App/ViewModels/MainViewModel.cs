using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvDeck.App.Localization;
using EnvDeck.Core;

namespace EnvDeck.App.ViewModels;

public static class Tabs
{
    public const int Profiles = 0, Environment = 1, Drift = 2, Backups = 3, Compare = 4, Search = 5, Settings = 6;
}

/// <summary>Values for the combo boxes in the variable grid.</summary>
public static class Options
{
    public static EnvScope[] Scopes { get; } = Enum.GetValues<EnvScope>();

    public static VarOp[] Ops { get; } = Enum.GetValues<VarOp>();

    public static string[] Kinds { get; } = ["Auto", nameof(ValueKind.String), nameof(ValueKind.ExpandString)];

    public static Choice[] ScopeFilters { get; } =
    [
        new("All", "ScopeAll"),
        new(nameof(EnvScope.User), "ScopeUser"),
        new(nameof(EnvScope.Machine), "ScopeMachine"),
    ];
}

public partial class MainViewModel : ObservableObject
{
    public MainViewModel()
    {
        Service = DeckService.CreateDefault();
        Secrecy.Use(Service);
        Loc.Instance.SetLanguage(Service.Settings.Language);
        Status = L.T("Ready");
        Profiles = new ProfilesViewModel(this);
        CurrentEnv = new EnvironmentViewModel(this);
        Drift = new DriftViewModel(this);
        Backups = new BackupsViewModel(this);
        Compare = new CompareViewModel(this);
        Search = new SearchViewModel(this);
        Settings = new SettingsViewModel(this);
        ReloadAll();
        if (Service.ExternalEdits.Count > 0)
            Status = L.T("HandEditsSaved", string.Join(", ", Service.ExternalEdits));
        Loc.Instance.LanguageChanged += RefreshTexts;
    }

    public DeckService Service { get; private set; }

    public ProfilesViewModel Profiles { get; }

    public EnvironmentViewModel CurrentEnv { get; }

    public DriftViewModel Drift { get; }

    public BackupsViewModel Backups { get; }

    public CompareViewModel Compare { get; }

    public SearchViewModel Search { get; }

    public SettingsViewModel Settings { get; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    // The status bar is one line; multi-line messages (e.g. validation errors) stay readable in its tooltip.
    partial void OnStatusChanged(string value)
    {
        var flat = string.Join(" ", value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (flat != value) Status = flat;
    }

    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    public bool IsElevated { get; } = RegistryEnvStore.IsElevated;

    public bool CanElevate => !IsElevated;

    public string Title =>
        $"EnvDeck {DeckService.ToolVersion}{(IsElevated ? " — " + L.T("Administrator") : "")}{(Service.Env.IsSandbox ? " — SANDBOX" : "")}";

    /// <summary>XAML follows a language change by itself; text built here in code is rebuilt.</summary>
    void RefreshTexts()
    {
        OnPropertyChanged(nameof(Title));
        Status = L.T("Ready");
        Profiles.Reload();
        Profiles.Editor?.Revalidate();
        Drift.Refresh();
        CurrentEnv.RefreshTexts();
        Backups.Refresh();
        Compare.RefreshTexts();
        Search.RefreshTexts();
        Settings.RefreshTexts();
    }

    /// <summary>Recreates the service, e.g. after the data folder changed.</summary>
    public void ReloadService()
    {
        Service = DeckService.CreateDefault();
        Secrecy.Use(Service);
        OnPropertyChanged(nameof(Title));
        ReloadAll();
    }

    public void ReloadAll()
    {
        Profiles.Reload();
        CurrentEnv.RefreshIfClean();
        Drift.Refresh();
        Backups.Refresh();
        Compare.RefreshSources();
        Settings.Load();
    }

    /// <summary>
    /// When the app opens: says so when a variable of a profile that is on was changed outside EnvDeck (only names are
    /// listed; the Drift tab has the values, masked where they are secret) and offers to open that tab.
    /// </summary>
    public void WarnAboutDrift()
    {
        Drift.Refresh();
        if (Drift.Items.Count == 0) return;
        var lines = Drift.Items.Take(8).Select(r => $"{r.Variable}  ({r.Profile})").ToList();
        if (Drift.Items.Count > 8) lines.Add(L.T("AndMore", Drift.Items.Count - 8));
        Status = L.T("DriftSummary", Drift.Items.Count);
        if (Dialogs.Confirm(L.T("DriftHeading", Drift.Items.Count), L.T("DriftBody", string.Join("\n", lines)),
                L.T("DriftReview"), L.T("Later")))
            SelectedTab = Tabs.Drift;
    }

    /// <summary>Called when the window gets focus: picks up CLI changes and JSON edited in another editor.</summary>
    public void OnActivated()
    {
        Run(() =>
        {
            var synced = Service.Profiles.SyncExternalEdits();
            if (synced.Count > 0)
            {
                Profiles.Reload();
                Status = L.T("HandEditsSaved", string.Join(", ", synced));
            }
            else
            {
                Profiles.RefreshActive();
            }
        });
    }

    /// <summary>Runs an operation and reports expected failures in a dialog instead of crashing.</summary>
    public bool Run(Action action, string? success = null)
    {
        try
        {
            action();
            if (success is not null) Status = success;
            return true;
        }
        catch (ElevationRequiredException ex)
        {
            Status = L.T("AdminNeededHeading");
            if (Dialogs.Confirm(L.T("AdminNeededHeading"), L.T("AdminNeededBody", ex.Scope), L.T("RestartAsAdmin")))
                RestartElevated();
            return false;
        }
        catch (Exception ex) when (ex is DeckException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = ex.Message;
            Dialogs.Error(ex.Message);
            return false;
        }
    }

    /// <summary>Ctrl+S: saves the profile being edited; in the Environment tab it applies the pending edits (it asks first).</summary>
    [RelayCommand]
    void SaveCurrent()
    {
        switch (SelectedTab)
        {
            case Tabs.Profiles when Profiles.SaveCommand.CanExecute(null):
                Profiles.SaveCommand.Execute(null);
                break;
            case Tabs.Environment when CurrentEnv.ApplyCommand.CanExecute(null):
                CurrentEnv.ApplyCommand.Execute(null);
                break;
        }
    }

    /// <summary>F5: reloads the live environment (asks before throwing away pending edits).</summary>
    [RelayCommand]
    void ReloadCurrent()
    {
        if (SelectedTab == Tabs.Environment) CurrentEnv.RefreshCommand.Execute(null);
    }

    [RelayCommand]
    void RestartElevated()
    {
        var path = Environment.ProcessPath!;
        // During development the app runs as "dotnet EnvDeck.App.dll"; pass the dll on.
        var args = Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{typeof(MainViewModel).Assembly.Location}\""
            : "";
        try
        {
            Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (Win32Exception)
        {
            Status = L.T("ElevationCancelled");
        }
    }

    [RelayCommand]
    void OpenDataFolder() => Shell.Open(Service.Paths.DataDir);
}

static class Shell
{
    public static void Open(string path)
    {
        if (Directory.Exists(path) || File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
