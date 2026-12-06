using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;

namespace WorkflowDesk;

internal sealed class MediaPreview(string home)
{
    private readonly string cache=Path.Combine(home,"Thumbnails");
    private readonly SemaphoreSlim processors=new(3,3);

    public async Task<(Stream Stream,string Mime)?> Thumbnail(MediaItem item)
    {
        if(item.Kind=="audio")return null;
        Directory.CreateDirectory(cache);
        var path=Path.Combine(cache,$"{item.Id}-{item.Updated.Ticks:x}-{item.Bytes:x}.jpg");
        if(!File.Exists(path))
        {
            await processors.WaitAsync();
            try
            {
                if(!File.Exists(path) && !await Task.Run(()=>WriteThumbnail(item,path)))return null;
            }
            finally {processors.Release();}
        }
        return (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete),"image/jpeg");
    }

    private static bool WriteThumbnail(MediaItem item,string path)
    {
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using var image=ReadThumbnail(item);
            if(image==null)return false;
            var scale=Math.Min(1,Math.Min(400d/image.Width,320d/image.Height));
            using var bitmap=new Bitmap(Math.Max(1,(int)(image.Width*scale)),Math.Max(1,(int)(image.Height*scale)),PixelFormat.Format24bppRgb);
            using(var g=Graphics.FromImage(bitmap))
            {
                g.Clear(Color.FromArgb(230,237,232));
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.DrawImage(image,0,0,bitmap.Width,bitmap.Height);
            }
            bitmap.Save(temp, ImageFormat.Jpeg);
            File.Move(temp,path,true);
            return true;
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or ExternalException or UnauthorizedAccessException)
        {return false;}
        finally {if(File.Exists(temp))File.Delete(temp);}
    }

    private static Bitmap? ReadThumbnail(MediaItem item)
    {
        if(item.Kind=="image")
        {
            try
            {
                using var file=File.Open(item.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var source=Image.FromStream(file,false,false);
                var scale=Math.Min(1,Math.Min(400d/source.Width,320d/source.Height));
                var image=new Bitmap(Math.Max(1,(int)(source.Width*scale)),Math.Max(1,(int)(source.Height*scale)));
                using var g=Graphics.FromImage(image);
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.DrawImage(source,0,0,image.Width,image.Height);
                return image;
            }
            catch(ArgumentException) { }
        }
        var iid=typeof(IThumbnail).GUID;
        if(FromPath(item.Path,IntPtr.Zero,ref iid,out var shell)!=0||shell==null)return null;
        try
        {
            if(shell.GetImage(new Size(400,320),8,out var bitmap)!=0||bitmap==IntPtr.Zero)return null;
            try {return Image.FromHbitmap(bitmap);}
            finally {DeleteObject(bitmap);}
        }
        finally {Marshal.ReleaseComObject(shell);}
    }

    [ComImport,InterfaceType(ComInterfaceType.InterfaceIsIUnknown),Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IThumbnail
    {
        [PreserveSig] int GetImage(Size bounds,uint flags,out IntPtr hBitmap);
    }

    [DllImport("Shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,EntryPoint="SHCreateItemFromParsingName")]
    private static extern int FromPath(string path,IntPtr context,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IThumbnail? item);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    public static (Stream Stream,int Code,string Headers) Open(MediaItem item,string? range)
    {
        var raw=File.Open(item.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        try
        {
            var length=raw.Length;
            long from=0,to=length-1;
            if(range!=null)
            {
                if(!RangeHeaderValue.TryParse(range,out var r)||r.Unit!="bytes"||r.Ranges.Count!=1)
                    return CloseWith416(raw,length);
                var span=r.Ranges.Single();
                if(!span.From.HasValue)
                    from=Math.Max(0,length-(span.To??0));
                else
                {
                    from=span.From.Value;
                    to=Math.Min(to,span.To??to);
                }
                if(from>=length||to<from)return CloseWith416(raw,length);
            }
            var count=to-from+1;
            var header=$"Content-Type: {item.Mime}\r\nContent-Length: {count}\r\nAccept-Ranges: bytes\r\nCache-Control: private, max-age=60";
            if(range!=null)header+=$"\r\nContent-Range: bytes {from}-{to}/{length}";
            return (new FileSlice(raw,from,count),range!=null?206:200,header);
        }
        catch {raw.Dispose();throw;}
    }

    private static (Stream,int,string) CloseWith416(Stream raw,long length)
    {
        raw.Dispose();
        return (Stream.Null,416,$"Content-Range: bytes */{length}");
    }

    private sealed class FileSlice:Stream
    {
        private readonly FileStream content;
        private readonly long first,count;
        public FileSlice(FileStream content,long first,long count)
        {
            this.content=content;this.first=first;this.count=count;content.Position=first;
        }
        public override bool CanRead=>true;
        public override bool CanWrite=>false;
        public override bool CanSeek=>true;
        public override long Length=>count;
        public override long Position {get=>content.Position-first;set=>Seek(value,SeekOrigin.Begin);}
        public override int Read(byte[] buffer,int offset,int length) =>
            content.Read(buffer,offset,(int)Math.Min(length,Math.Max(0,count-Position)));
        public override long Seek(long offset,SeekOrigin origin)
        {
            var position=origin switch {SeekOrigin.Current=>Position+offset,SeekOrigin.End=>count+offset,_=>offset};
            if(position<0||position>count)throw new IOException("读取位置超出产物范围。");
            content.Position=first+position;
            return position;
        }
        public override void Flush(){}
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if(disposing)content.Dispose();
            base.Dispose(disposing);
        }
    }
}
