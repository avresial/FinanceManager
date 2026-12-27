using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Api.Features.Identity.Guest;

/// <summary>Limits for demo (guest) sessions. Every server instance counts its own sessions.</summary>
public sealed class GuestSessionOptions
{
    public const string SectionName = "GuestSessions";

    /// <summary>Most demo sessions held at once, including those still being prepared.</summary>
    [Range(1, 100_000)]
    public int MaxActiveSessions { get; set; } = 200;

    /// <summary>Most active and preparing demo sessions allowed from one client address.</summary>
    [Range(1, 200)]
    public int MaxSessionsPerClientAddress { get; set; } = 5;

    /// <summary>Most demo sessions seeded at the same time.</summary>
    [Range(1, 64)]
    public int MaxConcurrentPreparations { get; set; } = 2;

    /// <summary>Most visitors waiting for a preparation place. Further visitors are refused at once.</summary>
    [Range(0, 1_000)]
    public int MaxWaitingPreparations { get; set; } = 20;

    /// <summary>Longest wait for a preparation place.</summary>
    [Range(0, 60)]
    public int PreparationWaitSeconds { get; set; } = 5;
}