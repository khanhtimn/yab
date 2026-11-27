using System.Runtime.InteropServices;
using System.Text;

namespace YabWindowsTrial;

internal static partial class AddressBridge
{
    [LibraryImport("YabAddress", EntryPoint = "yab_address_v1")]
    private static partial int Parse(byte[] input, int inputLength, [Out] byte[]? output, int capacity);

    internal static string? Resolve(string typed)
    {
        if (string.IsNullOrWhiteSpace(typed))
            return null;
        var input = Encoding.UTF8.GetBytes(typed);
        var length = Parse(input, input.Length, null, 0);
        if (length <= 0)
            return null;
        var output = new byte[length];
        if (Parse(input, input.Length, output, output.Length) != length)
            throw new InvalidOperationException("The address changed while copying it.");
        var url = Encoding.UTF8.GetString(output);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme is "http" or "https") ? url : null;
    }
}
