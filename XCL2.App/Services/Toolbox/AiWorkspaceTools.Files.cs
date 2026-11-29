using System.IO;

namespace XCL2.App.Services;

internal static partial class AiWorkspaceTools
{
    private static void RegisterFiles(AiToolRegistry r)
    {
        r.Add("fs_sha256", "workspace", "计算工作区文件的 SHA-256 校验值，最大 64 MiB。", "path:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var file = Open(c,S(a,"path"));
            return AiToolResult.Json(new { bytes = file.Length, sha256 = Hash(file,MaxFileBytes,ct) });
        });
        r.Add("fs_compare_bytes", "workspace", "逐字节比较两个文件，给出首个不同字节的偏移。", "left:string right:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var left = Open(c,S(a,"left"));
            using var right = Open(c,S(a,"right"));
            long common = Math.Min(left.Length,right.Length), offset = 0;
            var x = new byte[65536];
            var y = new byte[65536];
            while (offset < common)
            {
                ct.ThrowIfCancellationRequested();
                int count = (int)Math.Min(x.Length,common-offset);
                left.ReadExactly(x.AsSpan(0,count));
                right.ReadExactly(y.AsSpan(0,count));
                if (!x.AsSpan(0,count).SequenceEqual(y.AsSpan(0,count)))
                {
                    int i = 0;
                    while (x[i] == y[i]) i++;
                    offset += i;
                    break;
                }
                offset += count;
            }
            bool same = offset == common && left.Length == right.Length;
            return AiToolResult.Json(new { equal = same, firstDifferentOffset = same ? (long?)null : offset,
                leftBytes = left.Length, rightBytes = right.Length });
        });
        r.Add("fs_hex_window", "workspace", "查看文件从指定字节偏移起的十六进制数据，最多 1024 字节。", "path:string offset?:int count?:int", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var f = Open(c,S(a,"path"),long.MaxValue);
            int offset = IntArg(a,"offset",0,0,int.MaxValue), count = IntArg(a,"count",128,1,1024);
            if (offset > f.Length) throw new ArgumentException("offset 超出文件末尾。");
            f.Position = offset;
            var bytes = new byte[(int)Math.Min(count,f.Length-offset)];
            f.ReadExactly(bytes);
            return AiToolResult.Json(new { offset, fileBytes = f.Length, hex = Convert.ToHexString(bytes) });
        });
        r.Add("fs_detect_format", "workspace", "根据文件头识别常见图片、归档、文档、媒体、数据库及可执行文件格式。", "path:string", AiToolScope.WorkspaceRead, (c,a,ct) =>
        {
            using var f = Open(c,S(a,"path"),long.MaxValue);
            var header = new byte[(int)Math.Min(32,f.Length)];
            f.ReadExactly(header);
            var type = "unknown";
            foreach (var (signature,format) in Signatures)
                if (header.AsSpan().StartsWith(signature)) { type = format; break; }
            if (header.Length >= 12 && header.AsSpan(0,4).SequenceEqual("RIFF"u8))
                type = System.Text.Encoding.ASCII.GetString(header,8,4) switch { "WAVE"=>"WAV", "AVI "=>"AVI", "WEBP"=>"WebP", _=>"RIFF" };
            else if (header.Length >= 12 && header.AsSpan(4,4).SequenceEqual("ftyp"u8)) type = "ISO base media";
            return AiToolResult.Json(new { format = type, extension = Path.GetExtension(S(a,"path")), header = Convert.ToHexString(header) });
        });
        r.Add("fs_save_byte_range", "workspace", "从文件提取指定字节范围，保存为新文件，单次最多 8 MiB。", "path:string output:string offset:int count:int", AiToolScope.Workspace, (c,a,ct) =>
        {
            using var input = Open(c,S(a,"path"),long.MaxValue);
            int offset = IntArg(a,"offset",0,0,int.MaxValue), count = IntArg(a,"count",0,1,8*1024*1024);
            if ((long)offset + count > input.Length) throw new ArgumentException("字节范围超出文件末尾。");
            input.Position = offset;
            return WriteNew(c,S(a,"output"),output=>
            {
                var buffer = new byte[Math.Min(65536,count)];
                for (int remaining = count; remaining > 0;)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = Math.Min(buffer.Length,remaining);
                    input.ReadExactly(buffer.AsSpan(0,n));
                    output.Write(buffer,0,n);
                    remaining -= n;
                }
            },ct);
        });
        r.Add("fs_concatenate_files", "workspace", "按 paths 的顺序将多个文件逐字节拼接为新文件，总计最多 64 MiB。", "paths:array output:string", AiToolScope.Workspace, (c,a,ct) =>
        {
            var inputs = Paths(a);
            return WriteNew(c,S(a,"output"),dest=>
            {
                foreach (var path in inputs)
                {
                    var remaining = MaxFileBytes - dest.Position;
                    using var src = Open(c,path,remaining);
                    Pump(src,dest,remaining,ct);
                }
            },ct);
        });
    }

    private static readonly (byte[] Bytes, string Name)[] Signatures =
    {
        (Convert.FromHexString("89504E470D0A1A0A"),"PNG"), (Convert.FromHexString("FFD8FF"),"JPEG"),
        ("GIF87a"u8.ToArray(),"GIF"), ("GIF89a"u8.ToArray(),"GIF"), ("BM"u8.ToArray(),"BMP"),
        (Convert.FromHexString("504B0304"),"ZIP"), (Convert.FromHexString("504B0506"),"ZIP"),
        (Convert.FromHexString("1F8B08"),"gzip"), (Convert.FromHexString("377ABCAF271C"),"7z"),
        ("Rar!"u8.ToArray(),"RAR"), ("%PDF-"u8.ToArray(),"PDF"), ("OggS"u8.ToArray(),"Ogg"),
        ("fLaC"u8.ToArray(),"FLAC"), ("ID3"u8.ToArray(),"ID3 audio"), ("SQLite format 3\0"u8.ToArray(),"SQLite"),
        ("MZ"u8.ToArray(),"DOS/Windows executable"), (Convert.FromHexString("7F454C46"),"ELF"),
        (Convert.FromHexString("CAFEBABE"),"Java class / universal Mach-O")
    };
}
