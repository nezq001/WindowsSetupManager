using System;

namespace Wsm {
    // Store UTC ticks for each channel. Only the settings view converts to local time.
    internal static class ReleaseSchedule {
        internal static string Key(bool beta) {
            return beta ? "LastBeta" : "LastStable";
        }

        // null means disabled. A stale or invalid timestamp is due at this startup.
        internal static DateTime? Next(long days,long last,DateTime now) {
            if(days!=1 && days!=7) return null;
            if(last<=0 || last>now.Ticks) return now;
            long interval=TimeSpan.FromDays(days).Ticks;
            if(now.Ticks-last>=interval) return now;
            return new DateTime(Math.Min(DateTime.MaxValue.Ticks,last+interval),DateTimeKind.Utc);
        }

        internal static string Describe(bool english,long days,long last,DateTime now) {
            var culture=System.Globalization.CultureInfo.GetCultureInfo(english?"en-US":"ru-RU");
            string previous=last>0 && last<=now.Ticks
                ? new DateTime(last,DateTimeKind.Utc).ToLocalTime().ToString("g",culture)
                : (english?"No successful check recorded":"Нет данных об успешной проверке");
            var next=Next(days,last,now);
            string timing=!next.HasValue
                ? (english?"Automatic checks are off.":"Автопроверка выключена.")
                : next.Value<=now
                    ? (english?"Next check at startup.":"Проверка при следующем запуске.")
                    : (english?"Next check on the first launch on or after ":"Проверка при первом запуске начиная с ")+
                        next.Value.ToLocalTime().ToString("g",culture)+".";
            return (english?"Last successful check — ":"Последняя успешная проверка — ")+previous+Environment.NewLine+timing;
        }
    }
}
