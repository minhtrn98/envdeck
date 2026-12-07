using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnvDeck.App.Localization;
using EnvDeck.Core;

namespace EnvDeck.App.ViewModels;

/// <summary>One variable of a profile that is on whose value was changed outside EnvDeck.</summary>
public sealed class DriftRow(DriftEntry entry)
{
    public DriftEntry Entry { get; } = entry;

    public string Profile => Entry.Profile;

    public string Variable => $"{Entry.Scope}\\{Entry.Name}";

    /// <summary>What the profile wrote (for a list variable, the entries it added). Secrets stay masked.</summary>
    public string Expected { get; } = entry.IsList
        ? L.T("DriftEntriesAdded", Secrecy.Show(entry.Name, entry.Expected))
        : Text(entry.Name, entry.Expected);

    public string Current { get; } = Text(entry.Name, entry.Current);

    static string Text(string name, string? value) => value is null ? L.T("ValueNotSet") : Secrecy.Show(name, value);
}

/// <summary>
/// Variables of profiles that are on that someone changed outside EnvDeck (the Windows dialog, an installer...).
/// Checked when the app opens and whenever it gets focus again, so the tab header can carry the count.
/// </summary>
public partial class DriftViewModel(MainViewModel main) : ObservableObject
{
    public ObservableCollection<DriftRow> Items { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand), nameof(AcceptCommand))]
    public partial DriftRow? Selected { get; set; }

    [ObservableProperty]
    public partial string TabHeader { get; set; } = L.T("TabDrift");

    [ObservableProperty]
    public partial string Summary { get; set; } = "";

    public bool HasDrift => Items.Count > 0;

    [RelayCommand]
    public void Refresh()
    {
        var keep = Selected?.Entry;
        Items.Clear();
        try
        {
            foreach (var entry in main.Service.FindDrift()) Items.Add(new DriftRow(entry));
        }
        catch (Exception ex) when (ex is DeckException or IOException or UnauthorizedAccessException)
        {
            // A broken journal is the Doctor's business; the tab just stays empty.
            main.Status = ex.Message;
        }
        Selected = keep is null ? null : Items.FirstOrDefault(r => r.Entry == keep);
        TabHeader = Items.Count == 0 ? L.T("TabDrift") : $"{L.T("TabDrift")} ({Items.Count})";
        Summary = Items.Count == 0 ? L.T("DriftNone") : L.T("DriftSummary", Items.Count);
        OnPropertyChanged(nameof(HasDrift));
    }

    bool HasSelection() => Selected is not null;

    /// <summary>Writes the profile again, so its variables get the values it defines (an automatic backup is taken first).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    void Restore()
    {
        if (Selected is not { } row) return;
        var name = row.Profile;
        if (!Dialogs.ConfirmWarning(L.T("DriftRestoreHeading", name), L.T("DriftRestoreBody", name), L.T("DriftRestore"))) return;

        main.Run(() =>
        {
            var result = main.Service.Apply(name);
            main.Status = L.T("ReappliedStatus", name, main.Service.Profiles.Get(name).Version, result.Changes.Count)
                          + (result.Warnings.Count > 0 ? $" {string.Join(" ", result.Warnings)}" : "");
        });
        main.CurrentEnv.RefreshIfClean();
        main.Backups.Refresh();
        main.Profiles.RefreshActive(); // refreshes this tab too
    }

    /// <summary>Takes the value that is there now as the expected one; the environment is not written.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    void Accept()
    {
        if (Selected is not { } row) return;
        var entry = row.Entry;
        if (main.Run(() => main.Service.AcceptDrift(entry.Profile, entry.Scope, entry.Name), L.T("DriftAccepted", row.Variable)))
            Refresh();
    }
}
