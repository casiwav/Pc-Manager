<#
.SYNOPSIS
  Compiles scanner/UI/Shaders/*.fx to the .ps files the app carries. Run it after changing a shader.
.DESCRIPTION
  Uses d3dcompiler_47.dll, which is part of Windows, so no SDK is needed.
#>
$ErrorActionPreference = "Stop"
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class ShaderBuild
{
    [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] IntPtr GetBufferSize(); }

    [DllImport("d3dcompiler_47.dll")]
    private static extern int D3DCompile(byte[] source, IntPtr size, string name, IntPtr defines, IntPtr include,
        string entry, string target, uint flags, uint flags2, out IBlob code, out IBlob errors);

    private static byte[] Bytes(IBlob blob)
    {
        var bytes = new byte[(int)blob.GetBufferSize()];
        Marshal.Copy(blob.GetBufferPointer(), bytes, 0, bytes.Length);
        return bytes;
    }

    public static string Compile(string path)
    {
        var source = File.ReadAllBytes(path);
        IBlob code, errors;
        var result = D3DCompile(source, (IntPtr)source.Length, Path.GetFileName(path), IntPtr.Zero, IntPtr.Zero, "main", "ps_3_0", 1 << 15, 0, out code, out errors);
        var said = errors == null ? "" : Encoding.ASCII.GetString(Bytes(errors)).TrimEnd('\0', '\n');
        if (result < 0) throw new Exception(said);
        var bytes = Bytes(code);
        File.WriteAllBytes(Path.ChangeExtension(path, ".ps"), bytes);
        return Path.GetFileName(path) + ": " + bytes.Length + " bytes " + said;
    }
}
'@
Get-ChildItem (Join-Path $PSScriptRoot "..\scanner\UI\Shaders\*.fx") | ForEach-Object { [ShaderBuild]::Compile($_.FullName) }
