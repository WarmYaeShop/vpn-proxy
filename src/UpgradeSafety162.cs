using System;
namespace EpicUA {
    static class UpgradeSafety162 {
        public static bool IsCurrentChain(string chainVersion) {
            // 1.64.7 and 1.64.8 retain the same capture profile. Twitch is an opt-in hot route.
            return chainVersion == Updater.Version ||
                ((chainVersion == "1.64.6" || chainVersion == "1.64.7") &&
                 string.Equals(Updater.Version, "1.64.8", StringComparison.Ordinal));
        }
        public static void RequireClosedGameForMigration(string chainVersion) {
            if(IsCurrentChain(chainVersion))return;
            if(Procs.Any("GenshinImpact")||Procs.Any("launcher_epic")||Procs.Any("FortniteClient-Win64-Shipping"))
                throw new InvalidOperationException("Закрой Genshin/Fortnite перед первым запуском обновления. Текущее VPN-соединение оставлено работающим. Затем снова открой VPN Proxy.");
        }
        public static void MigrateLogin(Settings settings, bool legacyAutoLogin) {
            // Either old opt-in enables the hostname filter. Both off stays off.
            settings.VpnGenshin |= legacyAutoLogin;
        }
    }
}
