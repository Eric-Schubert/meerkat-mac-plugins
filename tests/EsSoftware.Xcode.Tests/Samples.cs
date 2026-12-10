namespace EsSoftware.Xcode.Tests;

internal static class Samples
{
    public const string Booted = "BBAAF98D-BFF8-4953-836F-B3B72738AB91";
    public const string ProMax = "0F5D4600-B461-4094-B57A-0E154C352708";
    public const string Duo = "D5E01F47-AB33-455F-BD5C-5610E6AA648B";
    public const string Older = "6C573271-A01A-40E5-A523-D85E612A8F1C";
    public const string Unavailable = "E1610A21-89FF-4370-B450-081E414C9C81";

    public const string Devices = """
        {
          "devices" : {
            "com.apple.CoreSimulator.SimRuntime.iOS-27-2-iPhone19-4" : [
              {
                "dataPath" : "\/Users\/someone\/Library\/Developer\/CoreSimulator\/Devices\/D5E01F47-AB33-455F-BD5C-5610E6AA648B\/data",
                "dataPathSize" : 18337792,
                "logPath" : "\/Users\/someone\/Library\/Logs\/CoreSimulator\/D5E01F47-AB33-455F-BD5C-5610E6AA648B",
                "udid" : "D5E01F47-AB33-455F-BD5C-5610E6AA648B",
                "isAvailable" : true,
                "deviceTypeIdentifier" : "com.apple.CoreSimulator.SimDeviceType.iPhone-Duo",
                "state" : "Shutdown",
                "name" : "iPhone Duo"
              }
            ],
            "com.apple.CoreSimulator.SimRuntime.iOS-27-2" : [
              {
                "dataPath" : "\/Users\/someone\/Library\/Developer\/CoreSimulator\/Devices\/0F5D4600-B461-4094-B57A-0E154C352708\/data",
                "dataPathSize" : 3791360000,
                "logPath" : "\/Users\/someone\/Library\/Logs\/CoreSimulator\/0F5D4600-B461-4094-B57A-0E154C352708",
                "udid" : "0F5D4600-B461-4094-B57A-0E154C352708",
                "lastUsedAt" : "2026-11-26T09:46:40Z",
                "isAvailable" : true,
                "logPathSize" : 548864,
                "deviceTypeIdentifier" : "com.apple.CoreSimulator.SimDeviceType.iPhone-18-Pro-Max",
                "state" : "Shutdown",
                "name" : "iPhone 18 Pro Max"
              },
              {
                "dataPath" : "\/Users\/someone\/Library\/Developer\/CoreSimulator\/Devices\/BBAAF98D-BFF8-4953-836F-B3B72738AB91\/data",
                "dataPathSize" : 5804896256,
                "logPath" : "\/Users\/someone\/Library\/Logs\/CoreSimulator\/BBAAF98D-BFF8-4953-836F-B3B72738AB91",
                "udid" : "BBAAF98D-BFF8-4953-836F-B3B72738AB91",
                "lastUsedAt" : "2026-11-28T03:25:00Z",
                "isAvailable" : true,
                "logPathSize" : 507904,
                "deviceTypeIdentifier" : "com.apple.CoreSimulator.SimDeviceType.iPhone-17",
                "state" : "Booted",
                "name" : "iPhone 17"
              }
            ],
            "com.apple.CoreSimulator.SimRuntime.iOS-27-0" : [
              {
                "dataPath" : "\/Users\/someone\/Library\/Developer\/CoreSimulator\/Devices\/6C573271-A01A-40E5-A523-D85E612A8F1C\/data",
                "dataPathSize" : 6229372928,
                "logPath" : "\/Users\/someone\/Library\/Logs\/CoreSimulator\/6C573271-A01A-40E5-A523-D85E612A8F1C",
                "udid" : "6C573271-A01A-40E5-A523-D85E612A8F1C",
                "lastUsedAt" : "2026-11-25T21:12:12Z",
                "isAvailable" : true,
                "deviceTypeIdentifier" : "com.apple.CoreSimulator.SimDeviceType.iPhone-18-Pro",
                "state" : "Shutdown",
                "name" : "iPhone 18 Pro"
              }
            ],
            "com.apple.CoreSimulator.SimRuntime.iOS-17-5" : [
              {
                "dataPath" : "\/Users\/someone\/Library\/Developer\/CoreSimulator\/Devices\/E1610A21-89FF-4370-B450-081E414C9C81\/data",
                "dataPathSize" : 1203453952,
                "logPath" : "\/Users\/someone\/Library\/Logs\/CoreSimulator\/E1610A21-89FF-4370-B450-081E414C9C81",
                "udid" : "E1610A21-89FF-4370-B450-081E414C9C81",
                "isAvailable" : false,
                "availabilityError" : "runtime profile not found using \"System\" match policy",
                "deviceTypeIdentifier" : "com.apple.CoreSimulator.SimDeviceType.iPhone-15",
                "state" : "Shutdown",
                "name" : "iPhone 15"
              }
            ]
          }
        }
        """;

    public const string Runtimes = """
        {
          "EDA8B631-9100-4861-8821-3A9394C71ACA" : {
            "build" : "24B91016s",
            "deletable" : true,
            "identifier" : "EDA8B631-9100-4861-8821-3A9394C71ACA",
            "kind" : "Patchable Cryptex Disk Image",
            "platformIdentifier" : "com.apple.platform.iphonesimulator",
            "runtimeIdentifier" : "com.apple.CoreSimulator.SimRuntime.iOS-27-2-iPhone19-4",
            "signatureState" : "Verified",
            "sizeBytes" : 8338867041,
            "state" : "Ready",
            "supportedArchitectures" : [ "arm64" ],
            "version" : "27.2"
          },
          "F114A907-0B8C-4761-8327-424D3E67D609" : {
            "build" : "24A434",
            "deletable" : false,
            "identifier" : "F114A907-0B8C-4761-8327-424D3E67D609",
            "kind" : "Bundled with Xcode",
            "lastUsedAt" : "2026-11-27T06:55:06Z",
            "platformIdentifier" : "com.apple.platform.iphonesimulator",
            "runtimeIdentifier" : "com.apple.CoreSimulator.SimRuntime.iOS-27-0",
            "sizeBytes" : 8067000161,
            "state" : "Ready",
            "version" : "27.0"
          },
          "F8B2B9CA-A90A-4B18-80BD-FCC9B4B0C3AF" : {
            "build" : "24B8117",
            "deletable" : true,
            "identifier" : "F8B2B9CA-A90A-4B18-80BD-FCC9B4B0C3AF",
            "kind" : "Patchable Cryptex Disk Image",
            "lastUsedAt" : "2026-11-28T03:25:01Z",
            "platformIdentifier" : "com.apple.platform.iphonesimulator",
            "runtimeIdentifier" : "com.apple.CoreSimulator.SimRuntime.iOS-27-2",
            "sizeBytes" : 8315434484,
            "state" : "Ready",
            "version" : "27.2"
          },
          "0B6E1D4C-2F3A-4C77-9E5B-7A1D2C3B4E5F" : {
            "build" : "22R5508b",
            "deletable" : true,
            "identifier" : "0B6E1D4C-2F3A-4C77-9E5B-7A1D2C3B4E5F",
            "platformIdentifier" : "com.apple.platform.watchsimulator",
            "runtimeIdentifier" : "com.apple.CoreSimulator.SimRuntime.watchOS-11-4",
            "sizeBytes" : 4125000000,
            "state" : "Unusable",
            "version" : "11.4"
          }
        }
        """;
}
