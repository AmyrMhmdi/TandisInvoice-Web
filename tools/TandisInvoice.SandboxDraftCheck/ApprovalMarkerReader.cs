using System.IO;
using System.Text;

public static class ApprovalMarkerReader
{
    public static string Read(string path)
    {
        // Allow completion of atomic rename, NOT concurrent writing. This grants no ACL rights.
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(file.Length!=32)throw new InvalidDataException("Incomplete or invalid approval marker.");
        var bytes=new byte[32];file.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes);
    }
}
