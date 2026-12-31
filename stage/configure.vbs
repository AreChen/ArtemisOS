Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
root = fso.GetParentFolderName(WScript.ScriptFullName)
frontend = root & "\update\frontend\ArtemisFrontend.exe"
If fso.FileExists(frontend) Then
    shell.Run Chr(34) & frontend & Chr(34) & " --configure", 1, False
    WScript.Quit 0
End If
ps = shell.ExpandEnvironmentStrings("%SystemRoot%") & "\System32\WindowsPowerShell\v1.0\powershell.exe"
command = Chr(34) & ps & Chr(34) & " -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File " & Chr(34) & root & "\configure.ps1" & Chr(34)
shell.Run command, 0, False
