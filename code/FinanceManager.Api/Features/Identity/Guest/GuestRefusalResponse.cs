using Microsoft.AspNetCore.Mvc;

namespace FinanceManager.Api.Features.Identity.Guest;

public static class GuestRefusalResponse
{
    public static IActionResult Create(HttpResponse response, GuestReservation refusal)
    {
        response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(refusal.RetryAfter.TotalSeconds))
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new ObjectResult("The demo is busy right now. Please try again later.")
        {
            StatusCode = StatusCodes.Status503ServiceUnavailable
        };
    }
}