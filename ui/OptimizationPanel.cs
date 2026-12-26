using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private readonly HashSet<string> privacyChosen=new HashSet<string>();
        private Guid? savedProfileId;
        private string tweakQuery=String.Empty;
        private bool favoritesOnly, selectedTweaksOnly;
        private string tweakCategory;
        private HashSet<string> favoriteKeys;
        private HashSet<string> Favorites(){
            if(favoriteKeys==null){
                favoriteKeys=new HashSet<string>();
                using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(PrefKey)) if(key!=null){
                    var values=key.GetValue("TweakFavorites") as string[];if(values!=null)favoriteKeys.UnionWith(values.Intersect(ProfileEngine.Keys));
                }
            }return favoriteKeys;
        }
        private string savedProfileName="";

        private string PresetLabel(string key){
            switch(key){
                case "Gaming":return T("Игры","Gaming");
                case "Work":return T("Работа","Work");
                case "Developer":return T("Разработка","Developer");
                case "Balanced":return T("Баланс","Balanced");
                default:return T("Пользовательский","Custom");
            }
        }
        private string PresetDetail(string key){
            switch(key){
                case "Gaming":return T("Игровой режим, захват и питание.","Game Mode, capture and power.");
                case "Work":return T("Удобство Проводника, рабочий стол и сбалансированное питание.","Explorer convenience, desktop and balanced power.");
                case "Developer":return T("Расширения, скрытые файлы, пути и инструменты разработки.","Extensions, hidden files, paths and developer tools.");
                case "Balanced":return T("Повседневное использование и приватность.","Everyday use and privacy.");
                default:return T("Выбор отдельных настроек.","Individual setting selection.");
            }
        }
        private void SelectPreset(string name){
            chosen.Clear();chosen.UnionWith(ProfileEngine.Preset(name));preset=name;
            savedProfileId=null;savedProfileName="";Render();
        }
        private void OpenWindowsSetting(string uri){
            Process.Start(new ProcessStartInfo("ms-settings:"+uri){UseShellExecute=true});
        }
        private void SettingButton(Panel row,string label,string uri){
            row.Children.Add(Btn(label+"  ↗",()=>OpenWindowsSetting(uri),false));
        }
        private void OptimizationTools(bool privacy){
            var panel=new StackPanel();panel.Children.Add(Txt(T("Системные параметры и диагностика","Windows settings and diagnostics"),16,Fg,true));
            var row=new WrapPanel{Margin=new Thickness(0,8,0,0)};panel.Children.Add(row);
            if(privacy){
                SettingButton(row,T("Диагностика и отзывы","Diagnostics & feedback"),"privacy-feedback");
                SettingButton(row,T("Разрешения приложений","App permissions"),"privacy");
                SettingButton(row,T("Фоновые разрешения приложений","Background app permissions"),"appsfeatures");
                SettingButton(row,T("История активности","Activity history"),"privacy-activityhistory");
                SettingButton(row,T("Поиск Windows","Search permissions"),"search-permissions");
            }else{
                row.Children.Add(Btn(T("Диагностика игр и дисплеев","Gaming and display diagnostics"),delegate{
                    bool english=en;RunRead("gaming-optimization",T("Игры, графика и питание","Gaming, graphics and power"),()=>GamingDiagnostics.Read(english));
                },false));
                row.Children.Add(Btn(T("Проверить среду разработки","Check developer environment"),delegate{
                    bool english=en;RunRead("developer-optimization",T("Среда разработки","Developer environment"),()=>DeveloperEnvironment.Report(english));
                },false));
                row.Children.Add(Btn(T("Выбрать инструменты разработки","Select developer tools"),delegate{
                    packages.Clear();packages.UnionWith(SoftwareEngine.DeveloperPreset());Go("software");
                },false));
                SettingButton(row,T("Игровой режим","Game Mode"),"gaming-gamemode");
                SettingButton(row,T("Игровые клипы","Captures"),"gaming-gamedvr");
                SettingButton(row,T("Игровая панель","Game Bar"),"gaming-gamebar");
                SettingButton(row,T("GPU, HAGS и графика","GPU and graphics settings"),"display-advancedgraphics-default");
                SettingButton(row,T("Мониторы и HDR","Displays and HDR"),"display");
                SettingButton(row,T("Питание и аккумулятор","Power and battery"),"powersleep");
                SettingButton(row,T("Автозагрузка","Startup"),"startupapps");
                SettingButton(row,T("Уведомления","Notifications"),"notifications");
                SettingButton(row,T("Для разработчиков","Developer settings"),"developers");
                SettingButton(row,T("Компоненты Windows","Optional features"),"optionalfeatures");
                SettingButton(row,T("Windows Update","Windows Update"),"windowsupdate");
                SettingButton(row,T("Визуальные эффекты","Visual effects"),"easeofaccess-visualeffects");
                SettingButton(row,T("Фоновые приложения","Background apps"),"appsfeatures");
            }
            panel.Children.Add(Txt(T("Эти кнопки открывают штатные параметры Windows или выполняют диагностику. Изменения в системных окнах управляются Windows.",
                "These buttons open Windows settings or collect diagnostics. Changes made in Windows settings are managed by Windows."),12,Muted,false));
            body.Children.Add(Surface(panel));
        }
        private void NamedProfiles(){
            var panel=new StackPanel();panel.Children.Add(Txt(T("Мои профили","My profiles"),17,Fg,true));
            SavedProfile[] profiles;
            try{profiles=ProfileLibrary.List();}
            catch(Exception error){panel.Children.Add(Txt(error.GetBaseException().Message,13,Muted,false));body.Children.Add(Surface(panel));return;}
            var select=new ComboBox{MinHeight=32,MaxWidth=440,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,8)};
            AutomationProperties.SetName(select,T("Сохранённые профили","Saved profiles"));
            foreach(var saved in profiles){
                var item=new ComboBoxItem{Content=saved.Name+"  ·  "+saved.Settings.Length,Tag=saved};select.Items.Add(item);
                if(savedProfileId==saved.Id)select.SelectedItem=item;
            }
            if(select.Items.Count>0&&select.SelectedIndex<0)select.SelectedIndex=0;
            if(select.Items.Count>0)panel.Children.Add(select);
            else panel.Children.Add(Txt(T("Сохраните выбранные настройки под своим названием.","Save selected settings under your own name."),13,Muted,false));
            Func<SavedProfile> selection=()=>select.SelectedItem==null?null:(SavedProfile)((ComboBoxItem)select.SelectedItem).Tag;
            var name=new TextBox{Text=savedProfileName,MaxLength=64,MinWidth=220,MinHeight=31,Padding=Pad(8,4),Background=Bg,Foreground=Fg,BorderBrush=Line,Margin=new Thickness(0,3,0,8),MaxWidth=440,HorizontalAlignment=HorizontalAlignment.Left};
            AutomationProperties.SetName(name,T("Название профиля","Profile name"));
            name.TextChanged+=delegate{savedProfileName=name.Text;};
            select.SelectionChanged+=delegate{var item=selection();name.Text=item==null?"":item.Name;};
            panel.Children.Add(Txt(T("Название профиля","Profile name"),12,Muted,false));panel.Children.Add(name);
            var buttons=new WrapPanel();panel.Children.Add(buttons);
            var load=Btn(T("Открыть профиль","Open profile"),delegate{
                var saved=selection();if(saved==null)return;
                chosen.Clear();chosen.UnionWith(saved.Settings);savedProfileId=saved.Id;savedProfileName=saved.Name;preset="";Render();
            },false);load.IsEnabled=profiles.Length>0;buttons.Children.Add(load);
            buttons.Children.Add(Btn(T("Сохранить новый","Save new profile"),delegate{
                string[] keys=Ordered(ProfileEngine.Keys,chosen);if(!EnsureSelected(keys))return;
                var saved=ProfileLibrary.Save(name.Text,keys);savedProfileId=saved.Id;savedProfileName=saved.Name;preset="";Render();
            },true));
            var update=Btn(T("Сохранить изменения","Save changes"),delegate{
                var existing=selection();if(existing==null)return;
                var keys=Ordered(ProfileEngine.Keys,chosen);if(!EnsureSelected(keys))return;
                if(!Confirm(T("Обновить профиль?","Update profile?"),existing.Name+"\n"+T("Сохранить текущий набор выбранных настроек?","Save the current selection to this profile?")))return;
                var saved=ProfileLibrary.Save(String.IsNullOrWhiteSpace(name.Text)?existing.Name:name.Text,keys,existing.Id);
                savedProfileId=saved.Id;savedProfileName=saved.Name;preset="";Render();
            },false);update.IsEnabled=profiles.Length>0;buttons.Children.Add(update);
            var delete=Btn(T("Удалить профиль","Delete profile"),delegate{
                var existing=selection();if(existing==null)return;
                if(!Confirm(T("Удалить сохранённый профиль?","Delete saved profile?"),existing.Name+"\n"+T("Настройки Windows не изменяются.","Windows settings are unaffected.")))return;
                ProfileLibrary.Delete(existing.Id);if(savedProfileId==existing.Id){savedProfileId=null;savedProfileName="";}Render();
            },false);delete.IsEnabled=profiles.Length>0;buttons.Children.Add(delete);
            body.Children.Add(Surface(panel));
        }
        private void RenderOptimization(string page){
            bool privacy=page=="privacy",showPresets=page=="optimization"||page=="profiles";
            var selected=privacy?privacyChosen:chosen;
            string[] keys=privacy?ProfileEngine.Keys.Where(k=>ProfileEngine.Category(k,true)=="Privacy").ToArray():ProfileEngine.Keys;
            Heading(Label(pages.First(p=>p.Id==page)),T("Настройте только выбранные параметры. Перед применением Winluma покажет исходное состояние и запишет его для отката.",
                "Choose the settings to change. Review the original state before Winluma applies and records it for rollback."));
            var presetButtons=new Dictionary<string,Button>();
            TextBlock presetInfo=null;
            if(showPresets){
                var panel=new StackPanel();var bar=new WrapPanel();panel.Children.Add(bar);
                foreach(string key in new[]{"Gaming","Work","Developer","Balanced"}){
                    string name=key;var button=Btn(PresetLabel(name),()=>SelectPreset(name),preset==name);
                    presetButtons.Add(name,button);bar.Children.Add(button);
                }
                presetInfo=Txt(PresetLabel(preset)+"  ·  "+PresetDetail(preset),13,Muted,false);panel.Children.Add(presetInfo);
                body.Children.Add(Surface(panel));
            }
            if(page=="profiles")NamedProfiles();
            if(page=="optimization"||privacy)OptimizationTools(privacy);
            var blocked=new Dictionary<string,string>();var controls=new Dictionary<string,CheckBox>();
            var states=new Dictionary<string,string>();
            foreach(string key in keys){
                try{states[key]=ProfileEngine.Current(key,en)+"  →  "+ProfileEngine.Target(key,en);}
                catch(Exception error){blocked[key]=error.GetBaseException().Message;}
            }
            string[] visible=keys;
            Panel sections=body;
            var categories=new StackPanel{Width=182,Margin=new Thickness(0,0,12,0)};
            if(page=="tweaks"){
                if(focusSetting!=null){tweakQuery="";favoritesOnly=false;selectedTweaksOnly=false;tweakCategory=ProfileEngine.Category(focusSetting,true);}
                var favorites=Favorites();var filters=new StackPanel();var bar=new WrapPanel();
                var query=new TextBox{Text=tweakQuery,Width=230,Margin=new Thickness(0,0,8,0),Padding=Pad(7,5),Background=Bg,Foreground=Fg,BorderBrush=Line};
                AutomationProperties.SetName(query,T("Поиск настроек","Filter settings"));bar.Children.Add(query);
                bar.Children.Add(Btn(T("Найти","Filter"),delegate{tweakQuery=query.Text.Trim();Render();},false));
                var only=new CheckBox{Content=Txt(T("Избранное","Favorites"),13,Fg,false),IsChecked=favoritesOnly,VerticalAlignment=VerticalAlignment.Center};
                only.Checked+=delegate{favoritesOnly=true;tweakQuery=query.Text.Trim();Render();};
                only.Unchecked+=delegate{favoritesOnly=false;tweakQuery=query.Text.Trim();Render();};bar.Children.Add(only);filters.Children.Add(bar);
                var picked=new CheckBox{Content=Txt(T("Только выбранное","Selected only"),13,Fg,false),Margin=new Thickness(12,0,0,0),IsChecked=selectedTweaksOnly,VerticalAlignment=VerticalAlignment.Center};
                picked.Click+=delegate{selectedTweaksOnly=picked.IsChecked==true;tweakQuery=query.Text.Trim();Render();};
                bar.Children.Add(picked);
                foreach(var category in new string[]{null}.Concat(keys.Select(k=>ProfileEngine.Category(k,true)).Distinct())){
                    string groupId=category;
                    string label=groupId==null?T("Все категории","All categories"):ProfileEngine.Category(keys.First(k=>ProfileEngine.Category(k,true)==groupId),en);
                    var tab=Btn(label,delegate{tweakCategory=groupId;tweakQuery=query.Text.Trim();Render();},groupId==tweakCategory);
                    tab.Content=Txt(label,13,tab.Foreground,groupId==tweakCategory);
                    AutomationProperties.SetName(tab,T("Категория: ","Category: ")+label);
                    categories.Children.Add(tab);
                }
                visible=keys.Where(k=>(tweakCategory==null||tweakCategory==ProfileEngine.Category(k,true))&&
                    (!selectedTweaksOnly||selected.Contains(k))&&(!favoritesOnly||favorites.Contains(k))&&(k+" "+ProfileEngine.Label(k,en)+" "+ProfileEngine.Detail(k,en)+" "+ProfileEngine.Category(k,en)).IndexOf(tweakQuery,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
                filters.Children.Add(Txt(T("Найдено ","Matches ")+visible.Length+" / "+keys.Length,12,Muted,false));body.Children.Add(Surface(filters));
            }
            var actions=new StackPanel();var ops=new WrapPanel();actions.Children.Add(ops);
            var summary=Txt("",13,Muted,false);actions.Children.Add(summary);
            var review=Btn(T("Просмотр изменений","Review changes"),delegate{
                string[] available=Ordered(keys,selected).Where(k=>!blocked.ContainsKey(k)).ToArray();if(!EnsureSelected(available))return;
                bool english=en;string title=T("Применить выбранные настройки?","Apply selected settings?");
                string details=ProfileEngine.Preview(available,english);
                var skipped=Ordered(keys,selected).Where(blocked.ContainsKey).ToArray();
                if(skipped.Length>0)details+="\n\n"+T("Недоступные настройки будут пропущены","Unavailable settings will be skipped")+"\n"+
                    String.Join("\n",skipped.Select(k=>ProfileEngine.Label(k,english)+" — "+blocked[k]));
                if(PreviewConfirm(title,details,T("Применить","Apply")))RunAction(title,()=>ProfileEngine.Apply(available,english));
            },true);ops.Children.Add(review);
            ops.Children.Add(Btn(T("Снять все отметки","Clear selection"),delegate{selected.Clear();if(!privacy)preset="";Render();},false));
            var reveal=Btn(T("Показать выбранное","Reveal selection"),delegate{
                tweakQuery="";favoritesOnly=false;tweakCategory=null;selectedTweaksOnly=true;Render();
            },false);
            if(page=="tweaks")ops.Children.Add(reveal);
            if(!privacy){
                ops.Children.Add(Btn(T("Импорт профиля","Import profile"),delegate{
                    string file=Browse(false,"wsm-profile");if(file==null)return;
                    var imported=ProfileEngine.Import(file);chosen.Clear();chosen.UnionWith(imported);preset="";savedProfileId=null;savedProfileName="";Render();
                },false));
                ops.Children.Add(Btn(T("Экспорт профиля","Export profile"),delegate{
                    var selectedKeys=Ordered(keys,selected);if(!EnsureSelected(selectedKeys))return;
                    string file=Browse(true,"wsm-profile");if(file!=null)ProfileEngine.Export(file,selectedKeys);
                },false));
            }
            body.Children.Add(Surface(actions));
            if(page=="tweaks"){
                var split=new DockPanel();
                DockPanel.SetDock(categories,Dock.Left);split.Children.Add(categories);
                sections=new StackPanel();split.Children.Add(sections);body.Children.Add(split);
                if(visible.Length==0)sections.Children.Add(Txt(T("Нет подходящих настроек","No matching settings"),14,Muted,false));
            }
            Action changed=()=>{
                int count=keys.Count(selected.Contains);int unavailable=keys.Count(k=>selected.Contains(k)&&blocked.ContainsKey(k));
                summary.Text=T("Выбрано ","Selected ")+count+(unavailable>0?"  ·  "+T("Недоступно ","Unavailable ")+unavailable:"");
                if(page=="tweaks"){
                    int hidden=selected.Except(visible).Count();
                    summary.Text+=T("  ·  Скрыто ","  ·  Hidden ")+hidden;
                    reveal.Visibility=hidden>0?Visibility.Visible:Visibility.Collapsed;
                }
                review.IsEnabled=count>unavailable;
                if(!privacy&&preset!=""&&!new HashSet<string>(ProfileEngine.Preset(preset)).SetEquals(chosen))preset="";
                if(presetInfo!=null)presetInfo.Text=PresetLabel(preset)+"  ·  "+PresetDetail(preset);
                foreach(var choice in presetButtons){bool active=choice.Key==preset;choice.Value.Background=active?Tint:Card;choice.Value.BorderBrush=active?Accent:Line;choice.Value.Foreground=active?Accent:Fg;}
            };
            foreach(var group in visible.GroupBy(key=>ProfileEngine.Category(key,en))){
                var panel=new StackPanel();panel.Children.Add(Txt(group.Key,17,Fg,true));
                foreach(string id in group){
                    string key=id;var row=new StackPanel{Margin=new Thickness(0,9,0,5)};
                    var check=new CheckBox{Tag=key,Foreground=Fg,IsChecked=selected.Contains(key),Content=Txt(ProfileEngine.Label(key,en),14,Fg,true)};
                    controls.Add(key,check);
                    if(page=="tweaks"){
                        var title=new DockPanel();var favorites=Favorites();
                        var star=Btn(favorites.Contains(key)?"★":"☆",delegate{
                            if(!favorites.Add(key))favorites.Remove(key);
                            using(var preference=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(PrefKey)) preference.SetValue("TweakFavorites",favorites.ToArray(),Microsoft.Win32.RegistryValueKind.MultiString);
                            Render();
                        },false);AutomationProperties.SetName(star,T("Изменить избранное: ","Toggle favorite: ")+ProfileEngine.Label(key,en));DockPanel.SetDock(star,Dock.Right);title.Children.Add(star);title.Children.Add(check);row.Children.Add(title);
                    }else row.Children.Add(check);
                    var detail=Txt(ProfileEngine.Detail(key,en),13,Muted,false);detail.Margin=new Thickness(0,3,0,4);
                    if(page=="tweaks"){
                        AutomationProperties.SetName(check,ProfileEngine.Label(key,en));
                        row.Children.Add(new Expander{Header=T("Описание","Details"),Foreground=Muted,Content=detail});
                    }else row.Children.Add(detail);
                    if(states.ContainsKey(key))row.Children.Add(Txt((page=="tweaks"?T("Сейчас → цель   ","Current → target   "):"")+states[key],13,Accent,true));else{check.IsEnabled=false;row.Children.Add(Txt(T("Недоступно","Unavailable")+"  ·  "+blocked[key],12,Muted,false));}
                    check.Checked+=delegate{
                        if(blocked.ContainsKey(key)){check.IsChecked=false;return;}
                        var conflict=ProfileEngine.ConflictGroup(key);
                        if(!String.IsNullOrEmpty(conflict))foreach(string other in selected.Where(k=>k!=key&&ProfileEngine.ConflictGroup(k)==conflict).ToArray()){
                            selected.Remove(other);CheckBox box;if(controls.TryGetValue(other,out box))box.IsChecked=false;
                        }
                        selected.Add(key);changed();
                    };
                    check.Unchecked+=delegate{
                        selected.Remove(key);
                        if(page=="tweaks"&&selectedTweaksOnly)Render();else changed();
                    };
                    var line=new Border{Child=row,BorderBrush=Line,BorderThickness=new Thickness(0,1,0,0)};panel.Children.Add(line);
                    if(key==focusSetting){line.BorderBrush=Accent;focusSetting=null;Dispatcher.BeginInvoke(new Action(()=>line.BringIntoView()));}
                }
                sections.Children.Add(Surface(panel));
            }
            changed();AddReadStatus();
        }
    }
}
