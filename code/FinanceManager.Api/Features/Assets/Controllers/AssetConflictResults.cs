using FinanceManager.Domain.Assets.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Assets.Controllers;

internal static class AssetConflictResults
{
    public static ObjectResult ChangeRefused(this ControllerBase controller, AssetChangeRefusedException exception) =>
        controller.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict, title: "The change was refused.",
            extensions: new Dictionary<string, object?> { ["reason"] = "concurrent-change" });
}