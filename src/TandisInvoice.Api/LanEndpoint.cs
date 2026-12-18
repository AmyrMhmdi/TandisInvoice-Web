using System;
using System.Net;
namespace TandisInvoice.Api;
public static class LanEndpoint
{
    public static string Validate(string prefix,string address)
    {
        if(!Uri.TryCreate(prefix,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.HostNameType!=UriHostNameType.Dns||
            !uri.Host.Contains('.')||uri.Host.EndsWith('.')||uri.Host.Contains('*')||uri.Host.Contains('+')||
            uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||uri.AbsolutePath!="/"||
            uri.Port is <1024 or >65535||uri.Port==5190||prefix!=$"https://{uri.Host}:{uri.Port}/"||
            !IPAddress.TryParse(address,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)
            throw new InvalidOperationException("Explicit HTTPS DNS prefix and private IPv4 address required.");
        var b=ip.GetAddressBytes();
        if(!(b[0]==10||b[0]==172&&b[1]>=16&&b[1]<=31||b[0]==192&&b[1]==168))
            throw new InvalidOperationException("Private LAN address required.");
        return prefix;
    }
}
