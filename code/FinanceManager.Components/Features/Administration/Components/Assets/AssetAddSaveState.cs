namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>Where a create request stands, including the lost-answer path where the outcome is not yet known.</summary>
public enum AssetAddSaveState
{
    Idle,
    Saving,
    Checking,
    NotSaved,
    Unconfirmed
}