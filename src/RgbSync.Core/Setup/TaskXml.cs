using System.Security;

namespace RgbSync.Core.Setup;

/// <summary>The two Windows tasks Control Center creates. Both run with administrator rights, so only an administrator may change them.</summary>
public static class TaskXml
{
    /// <summary>The sensor helper. No trigger: it only runs when Control Center asks.</summary>
    public static string Sensors(string exe, string userSid) => Build(exe, $"--user {userSid}", userSid, atSignIn: false,
        "Reads temperatures, fan speeds and drive health for Control Center, and sets the fan speeds when fan control is on. Started by Control Center, and stops when Control Center closes.");

    /// <summary>OpenRGB with its server on, minimised, shortly after sign-in.</summary>
    public static string OpenRgb(string exe, string userSid) => Build(exe, "--server --startminimized", userSid, atSignIn: true,
        "Starts OpenRGB for Control Center. OpenRGB needs administrator rights to reach the RAM lights.");

    // The person may start the task (FR + FX) but not change it.
    private static string Build(string exe, string arguments, string userSid, bool atSignIn, string description) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>{E(description)}</Description>
            <SecurityDescriptor>D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;{E(userSid)})</SecurityDescriptor>
          </RegistrationInfo>
          <Triggers>{(atSignIn ? $"<LogonTrigger><Enabled>true</Enabled><UserId>{E(userSid)}</UserId><Delay>PT15S</Delay></LogonTrigger>" : "")}</Triggers>
          <Principals>
            <Principal id="Author">
              <UserId>{E(userSid)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>"{E(exe)}"</Command>
              <Arguments>{E(arguments)}</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    private static string E(string s) => SecurityElement.Escape(s);
}
