Option Explicit
' Started by winpeshl.ini after wpeinit. Runs Startup.cmd without a console window and, if
' Disk Tool ever stops, blocks the session with a warning instead of leaving it unprotected.
Dim shell, result
Set shell = CreateObject("WScript.Shell")

result = shell.Run("cmd.exe /c ""X:\Tools\GeckoFE\Startup.cmd""", 0, True)

If result <> 0 Then
    shell.Popup "The session manager exited unexpectedly (" & result & "). Acquisition is not authorised. Shut down and investigate the boot logs.", 0, "GeckoFE startup failed", 16
    Do
        WScript.Sleep 1000
    Loop
End If
