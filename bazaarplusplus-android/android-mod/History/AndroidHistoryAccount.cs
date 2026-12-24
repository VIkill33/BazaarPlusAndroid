using System.Globalization;
using TheBazaar.AppFramework;
using TheBazaar.Auth;

namespace BazaarPlusPlus.Android;

internal static class AndroidHistoryAccount
{
    // PlayerProfile.AccountId stays empty on SDK clients. Never reuse a previous login.
    internal static string? Current
    {
        get
        {
            var session = Services.TryGet<AccountSessionCoordinator>(out _);
            if (session == null) return null;
            var id = NativeNullableValue.Read<long>(session, "get_AccountId");
            return id is > 0 ? id.Value.ToString(CultureInfo.InvariantCulture) : null;
        }
    }
}
