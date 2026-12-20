using Pinmeld.Api.Features.Storage;
using YDotNet.Document.Cells;

namespace Pinmeld.Api.Features.Docs;

internal sealed class BoardPictures : IBoardPictures
{
    public HashSet<string> MediaIds(byte[]? state, IEnumerable<byte[]> updates)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using var ydoc = DocText.Load(state, updates);
        var cardsMap = ydoc.Map("cards");
        using var read = ydoc.ReadTransaction();
        foreach (var (_, value) in cardsMap.Iterate(read))
        {
            if (value.Tag == OutputTag.Map && BoardContents.Str(value.Map.Get(read, "mediaId")) is { } id)
            {
                ids.Add(id);
            }
        }

        return ids;
    }
}
