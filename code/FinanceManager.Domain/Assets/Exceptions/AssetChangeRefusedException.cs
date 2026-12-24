namespace FinanceManager.Domain.Assets.Exceptions;

/// <summary>
/// Thrown when a change to the asset catalog collides with another one made at the same moment. Nothing was saved.
/// The API sends the message with a 409.
/// </summary>
public class AssetChangeRefusedException(Exception? innerException = null)
    : InvalidOperationException("Another change was made at the same moment. Reload the asset and try again.", innerException);