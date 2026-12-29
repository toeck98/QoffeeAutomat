using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using QoffeeAutomat.Core.GHelper;

namespace QoffeeAutomat.Platform.Windows.Sessions;

/// <summary>
/// The <see cref="IAsusFirmware"/> of Windows (PLAN.md S11, D-058, T728): the methods <c>DSTS</c> and <c>DEVS</c> of the class
/// <c>AsusAtkWmi_WMNB</c> in <c>root\wmi</c>, which the ASUS System Control Interface driver provides. The calls need administrator rights, so
/// the service makes them. On a PC without the driver every call answers that there is nothing.
/// </summary>
public sealed class AsusWmiFirmware : IAsusFirmware
{
    private const string Scope = @"root\wmi";
    private const string Query = "SELECT * FROM AsusAtkWmi_WMNB";

    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public uint? GetStatus(uint deviceId)
    {
        return Call("DSTS", "device_status", parameters => parameters["Device_ID"] = deviceId);
    }

    /// <inheritdoc />
    public bool SetStatus(uint deviceId, uint value)
    {
        uint? result = Call("DEVS", "result", parameters =>
        {
            parameters["Device_ID"] = deviceId;
            parameters["Control_status"] = value;
        });
        return result == 1;
    }

    private static uint? Call(string method, string output, Action<ManagementBaseObject> fill)
    {
        try
        {
            var options = new System.Management.EnumerationOptions { Timeout = CallTimeout, ReturnImmediately = true };
            using var searcher = new ManagementObjectSearcher(new ManagementScope(Scope), new ObjectQuery(Query), options);
            using ManagementObjectCollection instances = searcher.Get();
            foreach (ManagementBaseObject item in instances)
            {
                using (item)
                {
                    if (item is not ManagementObject instance)
                    {
                        continue;
                    }

                    using ManagementBaseObject parameters = instance.GetMethodParameters(method);
                    fill(parameters);
                    using ManagementBaseObject? answer = instance.InvokeMethod(method, parameters, new InvokeMethodOptions { Timeout = CallTimeout });
                    return answer?[output] is { } value ? Convert.ToUInt32(value, CultureInfo.InvariantCulture) : null;
                }
            }

            return null;
        }
        catch (Exception exception) when (exception is ManagementException
            or COMException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException
            or FormatException
            or InvalidCastException
            or OverflowException)
        {
            return null;
        }
    }
}
