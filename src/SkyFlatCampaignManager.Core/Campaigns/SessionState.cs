namespace SkyFlatCampaignManager.Core.Campaigns;

/// <summary>Session state reported to the sequencer UI and lifecycle events.</summary>
public enum SessionState
{
    Idle,
    CheckingCampaign,
    CheckingEquipment,
    WaitingForAstronomicalWindow,
    WaitingForFilter,

    /// <summary>Unsaved probe exposures before NINA's exposure search (<see cref="Acquisition.SkyPreCheck"/>).</summary>
    CheckingSky,
    SelectingFilter,

    /// <summary>NINA's Twilight Sky Flats instruction is running for one filter; SFCM gates its saves.</summary>
    Acquiring,

    /// <summary>Waiting for NINA to confirm that forwarded files were written.</summary>
    ConfirmingSaves,

    Completed,
    StoppedByWindow,
    StoppedByTimeout,
    Cancelled,
    Faulted
}
