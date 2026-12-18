using System.IO;
using System.Security.Cryptography;
using TandisInvoice.Infrastructure.Backup;
namespace TandisInvoice.Tests;
public sealed class RestoreCapacityTests
{
    [Fact] public void CapacityAggregatesSameVolumeAndChecksEveryDistinctVolume()
    {
        const long reserve=64L*1024*1024;
        var allocations=new[]{("upload",100L),("data",200L),("log",300L),("tempdb",400L)};
        string Volume(string path)=>path=="tempdb"?"temp":"shared";
        var seen=new HashSet<string>();
        RestoreCapacity.RequireSpace(allocations,Volume,root=>{seen.Add(root);return reserve+(root=="shared"?600:400);});
        Assert.Equal(2,seen.Count);
        Assert.Throws<RestoreFileValidationException>(()=>RestoreCapacity.RequireSpace(allocations,Volume,root=>reserve+(root=="shared"?599:400)));
        Assert.Throws<RestoreFileValidationException>(()=>RestoreCapacity.RequireSpace(allocations,Volume,root=>reserve+(root=="shared"?600:399)));
    }
    [Fact] public void OverflowAndNegativeBudgetsFailClosed()
    {
        Assert.Throws<OverflowException>(()=>RestoreCapacity.RequireSpace(new[]{("v",long.MaxValue),("v",1L)},_=>"v",_=>long.MaxValue));
        Assert.Throws<OverflowException>(()=>RestoreCapacity.RequireSpace(new[]{("v",long.MaxValue)},_=>"v",_=>long.MaxValue));
        Assert.Throws<InvalidDataException>(()=>RestoreCapacity.RequireSpace(new[]{("v",-1L)},_=>"v",_=>long.MaxValue));
        Assert.Throws<OverflowException>(()=>ManualBackupChannel.RequireRestoreUploadSpace(long.MaxValue,long.MaxValue));
        Assert.Throws<InvalidOperationException>(()=>ManualBackupChannel.RequireRestoreUploadSpace(1535,512));
        ManualBackupChannel.RequireRestoreUploadSpace(1536,512);
    }
    [Fact] public async Task GreaterThan128MiBStreamsExactBytesAndRetainsHashWithoutWholeFileBuffering()
    {
        using var f=new Fixture();const long length=128L*1024*1024+513;var id=Guid.NewGuid();string hash;
        using(var reference=new Zeros(length))hash=Convert.ToHexString(SHA256.HashData(reference));
        using var body=new Zeros(length);
        Assert.Equal("Queued",(await f.Api.UploadRestore(id,"synthetic","large.bak",length,hash,body,default)).State);
        var path=Path.Combine(f.Requests,id.ToString("N")+".upload.bak");Assert.Equal(length,new FileInfo(path).Length);
        using var stored=File.OpenRead(path);Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(stored)));Assert.InRange(body.LargestRead,1,65536);
    }
    [Fact] public async Task CancellationIntegrityAndOverflowNeverPublishARequest()
    {
        using var f=new Fixture();var id=Guid.NewGuid();using var stop=new CancellationTokenSource();
        using(var body=new Zeros(1024,()=>stop.Cancel()))await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>f.Api.UploadRestore(id,"synthetic","a.bak",1024,new string('A',64),body,stop.Token));
        Assert.Empty(Directory.GetFiles(f.Requests,"*.restore.json"));Assert.Empty(Directory.GetFiles(f.Requests,"*.upload.tmp"));
        using(var body=new Zeros(1024))await Assert.ThrowsAsync<InvalidDataException>(()=>f.Api.UploadRestore(id,"synthetic","a.bak",1024,new string('A',64),body,default));
        using(var body=new Zeros(511))await Assert.ThrowsAsync<InvalidDataException>(()=>f.Api.UploadRestore(id,"synthetic","a.bak",512,new string('A',64),body,default));
        using(var body=new Zeros(1025))await Assert.ThrowsAsync<InvalidDataException>(()=>f.Api.UploadRestore(id,"synthetic","a.bak",1024,new string('A',64),body,default));
        using(var body=new Zeros(0))await Assert.ThrowsAsync<OverflowException>(()=>f.Api.UploadRestore(id,"synthetic","a.bak",long.MaxValue,new string('A',64),body,default));
        Assert.Empty(Directory.GetFiles(f.Requests,"*.restore.json"));Assert.Empty(Directory.GetFiles(f.Requests,"*.upload.bak"));Assert.Empty(Directory.GetFiles(f.Requests,"*.upload.tmp"));
    }
    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"TandisCapacity-"+Guid.NewGuid().ToString("N"));
        public string Requests=>Path.Combine(root,"Requests");public ManualBackupChannel Api{get;}
        public Fixture(){Directory.CreateDirectory(Requests);Directory.CreateDirectory(Path.Combine(root,"Results"));Api=new(root,(_,_,_)=>{});}
        public void Dispose()=>Directory.Delete(root,true);
    }
    private sealed class Zeros(long length,Action? onRead=null):Stream
    {
        private long position;public int LargestRead{get;private set;}
        public override int Read(byte[] buffer,int offset,int count){LargestRead=Math.Max(LargestRead,count);var n=(int)Math.Min(count,length-position);Array.Clear(buffer,offset,n);position+=n;onRead?.Invoke();return n;}
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)
        {cancellationToken.ThrowIfCancellationRequested();LargestRead=Math.Max(LargestRead,buffer.Length);var n=(int)Math.Min(buffer.Length,length-position);buffer.Span[..n].Clear();position+=n;onRead?.Invoke();cancellationToken.ThrowIfCancellationRequested();return ValueTask.FromResult(n);}
        public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
        public override long Length=>length;public override long Position{get=>position;set=>throw new NotSupportedException();}
        public override void Flush(){}public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
}
