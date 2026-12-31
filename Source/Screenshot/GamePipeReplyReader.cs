using System.Text;

namespace ScreenshotTranslationUiTester;

// One response per LF, one outstanding request. StreamReader.ReadAsync can
// try to fill a character buffer after consuming a complete 4096-byte block.
// If that block ended in LF the peer is already waiting for our next request.
// Locate the ASCII delimiter in every raw read, even when the buffer is full.
internal sealed class GamePipeReplyReader(Stream pipe)
{
    private const int Limit=8*1024*1024;
    private const int Block=8192;
    private readonly byte[] bytes=new byte[Block];
    private readonly char[] chars=new char[Block+1]; // a split 4-byte scalar can finish with one byte
    private readonly Decoder decoder=new UTF8Encoding(false,true).GetDecoder();
    private int offset,available;

    internal async Task<string> ReadLineAsync(CancellationToken cancellation)
    {
        StringBuilder? parts=null;
        while(true)
        {
            if(offset==available)
            {
                available=await pipe.ReadAsync(bytes.AsMemory(),cancellation).ConfigureAwait(false);
                offset=0;
                if(available==0)throw new IOException("游戏连接已关闭。");
            }
            int end=Array.IndexOf(bytes,(byte)'\n',offset,available-offset);
            int count=(end<0?available:end)-offset;
            int length=decoder.GetChars(bytes,offset,count,chars,0,flush:end>=0);
            offset=end<0?available:end+1;
            if((parts?.Length??0)+length>Limit)throw new IOException("游戏返回的数据超过限制。");
            if(end>=0&&parts is null)return new string(chars,0,length);
            (parts??=new StringBuilder()).Append(chars,0,length);
            if(end>=0)return parts.ToString();
        }
    }
}
