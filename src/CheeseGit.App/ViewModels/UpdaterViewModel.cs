using System.ComponentModel;
using CheeseGit.App.Services;
using CheeseSolutions.Avalonia.Updates;

namespace CheeseGit.App.ViewModels;

/// <summary>
/// CheeseGit's side of the suite's update banner (<see cref="UpdateBannerViewModel"/>, CheeseSolutions.Avalonia,
/// CheeseHub ADR 0018): messages go to the alert strip, links to the browser, and What's new opens as a dialog.
/// </summary>
internal sealed class UpdaterHost(MainViewModel owner) : IUpdateHost
{
    public void Notify(string message)
    {
        if (message.StartsWith("Could not", StringComparison.Ordinal)) owner.ShowError(message);
        else owner.ShowInfo(message);
    }

    public Task OpenUrlAsync(string url) => owner.OpenUrlAsync(url);

    /// <summary>
    /// "Check for Updates" lives in the options menu, away from Settings' status line: its result (up to date, or why
    /// the check failed) shows as an alert unless the banner offers the update. What's new opens as a dialog.
    /// </summary>
    public static UpdateBannerViewModel Create(MainViewModel owner, IUpdateService service)
    {
        var flow = new UpdateFlow(service, owner.Store.Settings.Updates.Bind(() => owner.Store.Save()), owner.AppVersion);
        var updater = new UpdateBannerViewModel(AppUpdates.Options(owner.AppVersion), flow, new UpdaterHost(owner));
        WhatsNewDialogViewModel? dialog = null;
        updater.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(UpdateBannerViewModel.LastCheck) when updater.LastCheck is { } result && !updater.ShowBanner:
                    if (result.StartsWith("Could not", StringComparison.Ordinal)) owner.ShowError(result);
                    else owner.ShowInfo(result);
                    break;
                case nameof(UpdateBannerViewModel.WhatsNewOpen) when updater.WhatsNewOpen && dialog is null:
                    dialog = new WhatsNewDialogViewModel(updater);
                    owner.ShowDialogFor(dialog);
                    break;
                case nameof(UpdateBannerViewModel.WhatsNewOpen) when !updater.WhatsNewOpen && dialog is { } open:
                    dialog = null;
                    open.Cancel();
                    break;
            }
        };
        return updater;
    }
}

/// <summary>Release notes of the version that just got installed: the suite's What's new in a CheeseGit dialog.</summary>
public sealed partial class WhatsNewDialogViewModel(UpdateBannerViewModel updater) : DialogViewModel
{
    public UpdateBannerViewModel Updater { get; } = updater;

    /// <summary>Closing the dialog (Esc, the backdrop) is the same as "Got it".</summary>
    public override void Cancel()
    {
        Updater.WhatsNewOpen = false;
        base.Cancel();
    }
}
