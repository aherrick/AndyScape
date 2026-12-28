using Windows.Networking.Connectivity;

namespace AndyScape.Services;

/// <summary>What Windows says about the internet. Unlike .NET's own check, virtual adapters don't count as a connection.</summary>
public static class Network
{
    public static bool IsOnline => NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
}
