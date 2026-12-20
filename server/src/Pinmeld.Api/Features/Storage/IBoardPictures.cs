namespace Pinmeld.Api.Features.Storage;

/// <summary>Which of a board's stored pictures are still on it. Docs knows how a board is kept; storage only needs the answer.</summary>
internal interface IBoardPictures
{
    /// <summary>The pictures on a board as it is now (state plus updates not yet merged into it), by media id.</summary>
    HashSet<string> MediaIds(byte[]? state, IEnumerable<byte[]> updates);
}
