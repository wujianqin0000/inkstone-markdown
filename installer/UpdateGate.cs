using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

internal static class UpdateGate {
    internal static string Name(string root) {
        using(var sha=SHA256.Create())return @"Local\InkstoneUpdate-"+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd('\\').ToLowerInvariant()))).Replace("-","").Substring(0,24);
    }
}
