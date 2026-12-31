using System.Diagnostics;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// GDI+ serializes outline lookup inside a process. For large multi-font projects
// let a bounded number of hidden Fusion workers build independent fonts. They
// receive only font resource bytes on stdin, never a game path or user settings.
internal static class DefoldFontWorker
{
    internal const string Switch="--defold-font";
    private const int Limit=64*1024*1024;
    private static string Font=>Path.Combine(AppContext.BaseDirectory,"adapters","gamemaker","bridge-font.otf");

    private static DefoldFontBuilder.Extension Build(byte[] source,bool bank,string? verificationFont)
    {
        var letters=verificationFont==null?DefoldFontBuilder.DefaultCharacters().Append(0x1e9e):null;
        string font=verificationFont??Font;
        return bank?DefoldGlyphBank.Extend(source,font,letters):DefoldFontBuilder.ExtendWithCoverage(source,font,letters);
    }

    internal static int Run()
    {
        try
        {
            if(!Console.IsInputRedirected||!Console.IsOutputRedirected)return 1;
            using var input=new BinaryReader(Console.OpenStandardInput());
            bool bank=input.ReadBoolean();
            int length=input.ReadInt32();
            if(length is <=0 or >Limit)return 1;
            byte[] source=new byte[length];
            input.BaseStream.ReadExactly(source);
            var result=Build(source,bank,null);
            using var output=new BinaryWriter(Console.OpenStandardOutput());
            var report=JsonSerializer.SerializeToUtf8Bytes(result.Coverage);
            output.Write(report.Length);
            output.Write(report);
            output.Write(result.Bytes.Length);
            output.Write(result.Bytes);
            return 0;
        }
        catch(Exception){return 1;}
    }

    private static DefoldFontBuilder.Extension FromWorker(string host,byte[] source,bool bank,int threads,string expectedHash)
    {
        var start=new ProcessStartInfo(host)
        {
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
            WorkingDirectory=AppContext.BaseDirectory,RedirectStandardInput=true,RedirectStandardOutput=true
        };
        start.ArgumentList.Add(Switch);
        start.Environment["DOTNET_PROCESSOR_COUNT"]=threads.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var child=Process.Start(start)??throw new IOException();
        void Stop()
        {
            try{if(!child.HasExited)child.Kill();}
            catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var registration=timeout.Token.Register(Stop);
        try
        {
            using(var input=new BinaryWriter(child.StandardInput.BaseStream))
            {
                input.Write(bank);
                input.Write(source.Length);
                input.Write(source);
            }
            using var output=new BinaryReader(child.StandardOutput.BaseStream);
            byte[] Read(int max)
            {
                int length=output.ReadInt32();
                if(length<=0||length>max)throw new IOException();
                var data=new byte[length];
                output.BaseStream.ReadExactly(data);
                return data;
            }
            var report=JsonSerializer.Deserialize<DefoldFontBuilder.CoverageReport>(Read(1024*1024));
            var bytes=Read(Limit);
            if(!child.WaitForExit(5000)||child.ExitCode!=0||report is null||
                report.FontHash!=expectedHash||report.OutputHash!=CatalogOrigins.Hash(bytes))throw new IOException();
            return new(bytes,report);
        }
        finally{Stop();}
    }

    internal static void Generate(DefoldArchive archive,List<(string Resource,bool Bank)> jobs,string? verificationFont,
        Dictionary<string,byte[]> changes,Dictionary<string,DefoldFontBuilder.CoverageReport> coverage)
    {
        string host=Path.Combine(AppContext.BaseDirectory,"GameTranslator.exe");
        int cpu=Environment.ProcessorCount;
        int width=Math.Min(jobs.Count,Math.Min(5,cpu/3));
        var memory=GC.GetGCMemoryInfo();
        if(verificationFont!=null||width<2||!File.Exists(host)||memory.TotalAvailableMemoryBytes<8L*1024*1024*1024||
            memory.HighMemoryLoadThresholdBytes-memory.MemoryLoadBytes<3L*1024*1024*1024)
            width=1;
        string hash=width>1?GameFontCoverage.Check(Font,"",1).FontHash:"";
        for(int start=0;start<jobs.Count;start+=width)
        {
            // Archive reads share a seek position. Commit in archive order so
            // shared glyph banks and previous installation receipts still match.
            var batch=jobs.GetRange(start,Math.Min(width,jobs.Count-start));
            var sources=batch.Select(job=>archive.Read(job.Resource)).ToArray();
            var results=new DefoldFontBuilder.Extension?[batch.Count];
            if(batch.Count>1)
            {
                Parallel.For(0,batch.Count,i=>
                {
                    try{results[i]=FromWorker(host,sources[i],batch[i].Bank,Math.Min(6,cpu/batch.Count),hash);}
                    catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidOperationException
                        or System.ComponentModel.Win32Exception or JsonException){ /* Retry locally below. */ }
                });
            }
            for(int i=0;i<batch.Count;i++)
            {
                var (name,bank)=batch[i];
                var result=results[i]??Build(sources[i],bank,verificationFont);
                changes[name]=result.Bytes;
                coverage[name]=result.Coverage;
            }
        }
    }
}
