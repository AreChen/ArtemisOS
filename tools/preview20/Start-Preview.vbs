Option Explicit
Dim shell, fso, root, powershell, script
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
root = fso.GetParentFolderName(WScript.ScriptFullName)
powershell = shell.ExpandEnvironmentStrings("%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe")
script = root & "\Install-Preview.ps1"
If shell.Run(Chr(34) & powershell & Chr(34) & " -NoProfile -NonInteractive -File " & Chr(34) & script & Chr(34), 0, True) <> 0 Then
    MsgBox "ArtemisOS initialization failed. Use Start-Preview.cmd to see the startup log.", 16, "ArtemisOS 17"
End If
