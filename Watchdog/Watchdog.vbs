Set WshShell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

appPath = fso.GetParentFolderName(WScript.ScriptFullName) & "\PisonetClient.exe"
flagFile = WshShell.ExpandEnvironmentStrings("%TEMP%") & "\pisonet_allow_exit.flag"

If fso.FileExists(flagFile) Then fso.DeleteFile(flagFile)

Do
    If fso.FileExists(flagFile) Then
        fso.DeleteFile(flagFile)
        WScript.Quit
    End If

    Set objWMIService = GetObject("winmgmts:\\.\root\cimv2")
    Set colProcesses = objWMIService.ExecQuery("Select * from Win32_Process Where Name = 'PisonetClient.exe'")

    If colProcesses.Count = 0 Then
        WshShell.Run """" & appPath & """", 1, False
    End If

    WScript.Sleep 1500
Loop
