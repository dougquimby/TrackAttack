namespace TrackAttack.Models;

/// <summary>Identifies one participant in a head-to-head quiz.</summary>
public enum HeadToHeadPlayer
{
    /// <summary>The player hosting the match.</summary>
    Host,
    /// <summary>The connected guest.</summary>
    Guest
}

/// <summary>Records which players earned each answer in one slot.</summary>
/// <param name="Number">The one-based song slot.</param>
/// <param name="TitleWinner">The player who guessed the title, if any.</param>
/// <param name="ArtistWinner">The player who guessed the artist, if any.</param>
/// <param name="Penalty">The power penalties accumulated for each player.</param>
public sealed record HeadToHeadSlot(int Number, HeadToHeadPlayer? TitleWinner, HeadToHeadPlayer? ArtistWinner, double Penalty);

/// <summary>Records the two scores and answer ownership for a head-to-head match.</summary>
/// <param name="HostPoints">The host's points after penalties.</param>
/// <param name="GuestPoints">The guest's points after penalties.</param>
/// <param name="Slots">The slots with claims or penalties.</param>
/// <param name="Completed">Whether the match finished rather than being abandoned.</param>
public sealed record HeadToHeadResult(double HostPoints, double GuestPoints, List<HeadToHeadSlot> Slots, bool Completed)
{
    /// <summary>Gets the guest name at the end of the match, or null for older results.</summary>
    public string? GuestName { get; init; }
}
