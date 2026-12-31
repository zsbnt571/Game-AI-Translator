using System.Text.Json;
namespace ScreenshotTranslationUiTester;

// The schema reader selects individual string nodes. Token offsets retain
// whitespace, BOM, escapes and unrelated strings with identical contents.
internal static class SelectedJsonText
{
    internal static byte[] Replace(byte[] input, JsonElement root, IReadOnlyList<(JsonElement Node,string Value)> selected, CancellationToken token)
    {
        if(selected.Count==0)return input;
        var order=new List<JsonElement>();
        int visited=0;
        void Visit(JsonElement e)
        {
            token.ThrowIfCancellationRequested();
            if(++visited>240000)throw new InvalidDataException();
            if(e.ValueKind==JsonValueKind.Array)
                foreach(var child in e.EnumerateArray())Visit(child);
            if(e.ValueKind==JsonValueKind.Object)
            {
                var fields=new HashSet<string>(StringComparer.Ordinal);
                foreach(var field in e.EnumerateObject())
                {
                    if(!fields.Add(field.Name))throw new InvalidDataException();
                    Visit(field.Value);
                }
            }
            if(e.ValueKind==JsonValueKind.String)order.Add(e);
        }
        Visit(root);
        int bom=input.AsSpan().StartsWith("\uFEFF"u8)?3:0;
        var reader=new Utf8JsonReader(input.AsSpan(bom),new JsonReaderOptions{MaxDepth=16});
        using var stream=new MemoryStream();
        int next=0,offset=0,applied=0;
        while(reader.Read())
        {
            if(reader.TokenType!=JsonTokenType.String)continue;
            token.ThrowIfCancellationRequested();
            if(next==order.Count)throw new InvalidDataException();
            var element=order[next++];
            if(!reader.ValueTextEquals(element.GetString()))throw new InvalidDataException();
            if(applied==selected.Count||!selected[applied].Node.Equals(element))continue;
            int start=checked((int)reader.TokenStartIndex+bom);
            byte[] encoded=JsonSerializer.SerializeToUtf8Bytes(selected[applied].Value);
            if(stream.Length+start-offset+encoded.Length>ScenarioCatalog.Limit)throw new InvalidDataException();
            stream.Write(input,offset,start-offset);
            stream.Write(encoded);
            offset=checked((int)reader.BytesConsumed+bom);
            applied++;
        }
        if(applied!=selected.Count||next!=order.Count||stream.Length+input.Length-offset>ScenarioCatalog.Limit)
            throw new InvalidDataException();
        stream.Write(input,offset,input.Length-offset);
        return stream.ToArray();
    }
}
