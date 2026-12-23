using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Wsm
{
    public static partial class SystemEngine
    {
        // Only optional Microsoft consumer apps. Family identity is rechecked by the deployment provider.
        private static readonly string[] OptionalApps = {
            "Microsoft.BingWeather", "Microsoft.BingNews", "Microsoft.MicrosoftSolitaireCollection",
            "Microsoft.WindowsFeedbackHub", "Microsoft.WindowsMaps"
        };

        public static SystemAction[] MaintenanceActions(string section, bool en)
        {
            var list = new List<SystemAction>();
            if (section == "apps")
                foreach (string name in OptionalApps)
                    list.Add(new SystemAction("maint.remove." + name, T(en,"Удалить ","Remove ") + name,
                        T(en,"Удаление для текущего пользователя. Локальные данные приложения могут быть потеряны. Автоматического отката нет. Повторная установка возможна при доступности приложения в Microsoft Store.",
                        "Remove for the current user. Local app data may be lost. Automatic undo is unavailable. Reinstallation depends on availability in Microsoft Store."), false));
            if (section == "recovery" || section == "repair")
                list.Add(new SystemAction("maint.protection", T(en,"Создать точку в защите системы","Create point in System Protection"),
                    T(en,"Откроется защита системы Windows. Для защищённого диска нажмите «Создать» и укажите описание.",
                    "Open Windows System Protection. For a protected drive, select Create and enter a description."), false));
            if (section == "services")
                list.Add(new SystemAction("maint.services", T(en,"Открыть управление службами","Open Services console"),
                    T(en,"Системная консоль показывает зависимости и доступные для вашей учётной записи действия. Изменения вступают в силу через Windows и не сохраняются в журнале отката WSM.",
                    "The system console shows dependencies and actions available to your account. Changes made there are outside WSM undo history."), false));
            return list.ToArray();
        }

        public static string Maintain(string id, bool en)
        {
            if (id == "maint.protection" || id == "maint.services")
            {
                bool services = id == "maint.services";
                string exe = SystemFile(services ? "mmc.exe" : "SystemPropertiesProtection.exe");
                if (!File.Exists(exe)) throw new FileNotFoundException(exe);
                var start = new ProcessStartInfo(exe, services ? "\"" + SystemFile("services.msc") + "\"" : "")
                { WorkingDirectory = Environment.SystemDirectory, UseShellExecute = true };
                using (Process.Start(start)) {}
                return T(en, "Запрошено открытие системного окна Windows.", "Requested the Windows management window.");
            }

            foreach (string name in OptionalApps)
                if (id == "maint.remove." + name)
                {
                    string outcome = PowerShellAppx(
                        "$family='" + name + "_8wekyb3d8bbwe';" +
                        "$all=@(Appx\\Get-AppxPackage -ErrorAction Stop);" +
                        "$hits=@($all | Where-Object {$_.PackageFamilyName -ceq $family});" +
                        "if($hits.Count -eq 0){'ABSENT';exit 0};" +
                        "if($hits.Count -ne 1){'BLOCKED';exit 0};$p=$hits[0];" +
                        "if($p.NonRemovable -ne $false -or $p.IsFramework -ne $false -or $p.IsResourcePackage -ne $false -or $p.IsDevelopmentMode -ne $false -or $p.SignatureKind -ne 'Store' -or $p.Status -ne 'Ok'){'BLOCKED';exit 0};" +
                        "foreach($other in $all){if($other.PackageFamilyName -ne $family -and ($other.Dependencies | Where-Object {$_.PackageFamilyName -eq $family})){'BLOCKED';exit 0}};" +
                        "Appx\\Remove-AppxPackage -Package $p.PackageFullName -ErrorAction Stop;" +
                        "if(Appx\\Get-AppxPackage -Name '" + name + "' | Where-Object {$_.PackageFamilyName -ceq $family}){'PRESENT'}else{'REMOVED'}",-1);
                    switch (outcome.Trim())
                    {
                        case "ABSENT": return T(en,"Приложение отсутствует у текущего пользователя.","App is absent for the current user.");
                        case "BLOCKED": return T(en,"Удаление недоступно. Не подтверждены тип, подпись, состояние пакета или отсутствие зависимых приложений.","Removal unavailable. Package type, signature, state or absence of dependent apps could not be confirmed.");
                        case "REMOVED": return T(en,"Удаление для текущего пользователя подтверждено.","Removal verified for the current user.");
                        default: throw new InvalidOperationException(T(en,"Не удалось подтвердить удаление.","Removal could not be verified."));
                    }
                }
            throw new ArgumentException("Unknown maintenance operation","id");
        }
    }
}
