// Separate armies: the guest is an allied player with its own army instead of a co-owner of player 1's.
// - A mission whose map has a second human (User) player besides player 1 is played this way: the guest takes the map
//   author's slot, with the forces the author placed there (CampaignMaps.BuildMission).
// - SeparateOptions.Armies "separate" (or SC2_COOP_SEPARATE=1) does it on a normal one-human Terran map too: the guest gets a
//   cloned slot, every other starting unit, half of everything harvested, player 1's supply and a building budget (Auto()).
// Mission script rewrites (both cases), applied by CampaignMaps.BuildMission:
// - Unit groups of player 1 (objective regions, counts, the defeat check) count both armies, and "owned by player 1" also
//   means "owned by the guest" (skipped when the map already counts the guest's units itself).
// - Money and tech given to player 1 (PlayerModifyProperty*, TechTree* setters) is mirrored to the guest; mission money can
//   be split instead (SeparateOptions.Money).
// - Units the mission gives player 1 once it is under way (rescues, reinforcements: UnitSetOwner, unit creation) go to the
//   player whose units are nearest, alternate, or go to both (SeparateOptions.Units). Heroes and anything given during a
//   cinematic stay player 1's.
// - Unit vision shared with player 1 is shared with the guest too; alliances with every other player are copied from
//   player 1 (except control and spending).
// - Money, tech and unit gifts are each left to the map when its script already does that kind for the guest's slot.
// - Player 1's victory or defeat is given to the guest's slot too, so the map's per-player end triggers run for the guest.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// Host's choices for missions with separate armies; the guest's launcher uses the host's (CampaignRun.ExchangeProfiles).
class SeparateOptions {
    // Mission-given units: "nearest" (the player whose units are closest: who found them), "alternate", "both".
    public string Units="nearest";
    // Money the mission gives once under way: "both" (each player gets the full amount) or "split" (half each).
    public string Money="both";
    // Missions without a second human slot: "shared" (one army, as always) or "separate" (automatic two-faction, Auto()).
    public string Armies="shared";
    public static readonly string[] ArmyChoices={"shared","separate"};
    // Credits, armory, research and mercenaries: "host" (the host's count for both) or "separate" (SeparateUpgrades).
    public string Upgrades="host";
    public static readonly string[] UpgradeChoices={"host","separate"};
    public static readonly string[] UnitChoices={"nearest","alternate","both"},MoneyChoices={"both","split"};
    public static string Clean(string v,string[] choices){return choices.Contains(v)?v:choices[0];}
}

static class SeparateArmies {
    static readonly string[][] Mirrored={
        new[]{"PlayerModifyPropertyFixed","int inProp, int inOper, fixed inVal","inProp, inOper, inVal"},
        new[]{"TechTreeAbilityAllow","abilcmd inAbilCmd, bool allow","inAbilCmd, allow"},
        new[]{"TechTreeBehaviorAllow","string behaviorType, bool allow","behaviorType, allow"},
        new[]{"TechTreeRequirementsEnable","bool enable","enable"},
        new[]{"TechTreeRestrictionsEnable","bool enable","enable"},
        new[]{"TechTreeUnitAllow","string unitType, bool allow","unitType, allow"},
        new[]{"TechTreeUpgradeAddLevel","string upgradeType, int levels","upgradeType, levels"},
        new[]{"TechTreeUpgradeAllow","string upgradeType, bool allow","upgradeType, allow"},
    };

    // Player-1 names in a script: 1, constants "= 1" and globals set once to 1 in InitGlobals (gv_pLAYER01_USER = 1;) whose
    // names say player 1 / user. Same for the guest's slot (the author's own name for it, e.g. gv_pLAYER01_USER2 = 14;).
    static List<string> Names(string s,int player) {
        var names=new List<string>{player.ToString()};
        string n=player.ToString();
        foreach(Match m in Regex.Matches(s,@"^(?:const int (gv_\w+) = "+n+@";|    (gv_\w+) = "+n+@";)",RegexOptions.Multiline)) {
            string name=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Value;
            if(!Regex.IsMatch(name,@"USER|PLAYER|_p\d+_|^gv_p\d+\b",RegexOptions.IgnoreCase))continue;
            if(!m.Groups[1].Success&&Regex.Matches(s,@"^\s*"+name+@" = ",RegexOptions.Multiline).Count!=1)continue;
            if(!m.Groups[1].Success&&!Regex.IsMatch(s,@"^int "+name+";",RegexOptions.Multiline))continue;
            names.Add(name);
        }
        return names.Distinct().ToList();
    }

    // Splits "f(a, g(b, c), "x,y")" at the top-level commas from an opening parenthesis; returns the index after the closing one.
    static int Args(string s,int open,List<string> args) {
        int depth=0,start=open+1;bool str=false;
        for(int i=open;i<s.Length;i++) {
            char c=s[i];
            if(str){if(c=='\\')i++;else if(c=='"')str=false;continue;}
            if(c=='"')str=true;
            else if(c=='(')depth++;
            else if(c==')'){depth--;if(depth==0){args.Add(s.Substring(start,i-start).Trim());return i+1;}}
            else if(c==','&&depth==1){args.Add(s.Substring(start,i-start).Trim());start=i+1;}
            else if(c==';'&&depth>0)return -1;
        }
        return -1;
    }
    // Rewrites calls name(...) whose argument at index `at` is one of `players`; rewrite gets the arguments, returns the new call.
    static string Calls(string s,string name,int count,int at,List<string> players,Func<List<string>,string> rewrite,ref int n) {
        var sb=new StringBuilder();int pos=0;
        foreach(Match m in Regex.Matches(s,@"\b"+name+@"\(")) {
            if(m.Index<pos)continue;
            var args=new List<string>();int end=Args(s,m.Index+m.Length-1,args);
            if(end<0||args.Count!=count||!players.Contains(args[at]))continue;
            sb.Append(s,pos,m.Index-pos).Append(rewrite(args));pos=end;n++;
        }
        return sb.Append(s,pos,s.Length-pos).ToString();
    }

    // A trigger on the pickup that pays someone. Blizzard's only count the pallets for an achievement (2026-11-29).
    static bool PaidByScript(string script,string ability) {
        foreach(Match m in Regex.Matches(script,"TriggerAddEventUnitAbility\\((\\w+),[^;]*AbilityCommand\\(\""+Regex.Escape(ability)+"\"")) {
            var f=Regex.Match(script,@"^bool "+m.Groups[1].Value+@"_Func ?\([^)]*\) ?\{.*?^\}",RegexOptions.Multiline|RegexOptions.Singleline);
            if(!f.Success||Regex.IsMatch(f.Value,@"PlayerModifyProperty|GivePlayerResources"))return true;
        }
        return false;
    }

    // Resource pickups done in game data (no script call): the pickup unit's auto-cast ability targets the unit that walks over
    // it and runs a CEffectModifyPlayer for that unit's player, e.g. the Liberty pallets' PickupMinerals100/PickupGas100
    // abilities (effects of the same names, 100 each). Liberty's two plus abilities in the map or its mods whose effect (or effect
    // set) is a player effect with resources: (ability, property 0 minerals / 1 vespene, amount). Abilities whose
    // trigger in the mission script pays resources itself are left out.
    public static List<Tuple<string,int,int>> Pickups(string install,SortedDictionary<string,byte[]> map,string script) {
        var list=new List<Tuple<string,int,int>>{Tuple.Create("PickupMinerals100",0,100),Tuple.Create("PickupGas100",1,100)};
        var docs=new List<string>();byte[] b;
        var files=new[]{@"Base.SC2Data\GameData\EffectData.xml",@"Base.SC2Data\GameData\AbilData.xml",@"Base.SC2Data\GameData.xml"};
        try {
            foreach(var mod in TeamColors.ModPaths(install,map.TryGetValue("DocumentInfo",out b)?b:null))
                foreach(var name in files)try{var d=MapArchive.ReadFile(mod,name);if(d!=null)docs.Add(Encoding.UTF8.GetString(d));}catch{}
        } catch(Exception e){Program.Log("Could not read the mods' pickup data: "+e.Message);}
        foreach(var name in files)if(map.TryGetValue(name,out b))docs.Add(Encoding.UTF8.GetString(b));
        string all=string.Join("\n",docs);
        var gains=new Dictionary<string,List<Tuple<int,int>>>();
        foreach(Match m in Regex.Matches(all,@"<CEffectModifyPlayer id=""(\w+)""[^>]*>(.*?)</CEffectModifyPlayer>",RegexOptions.Singleline)) {
            var r=Regex.Matches(m.Groups[2].Value,@"<Resources index=""(Minerals|Vespene)"" value=""(\d+)""").Cast<Match>()
                .Select(x=>Tuple.Create(x.Groups[1].Value=="Minerals"?0:1,int.Parse(x.Groups[2].Value))).Where(x=>x.Item2>0).ToList();
            if(r.Count>0)gains[m.Groups[1].Value]=r;
        }
        var sets=new Dictionary<string,List<string>>();
        foreach(Match m in Regex.Matches(all,@"<CEffectSet id=""(\w+)""[^>]*>(.*?)</CEffectSet>",RegexOptions.Singleline))
            sets[m.Groups[1].Value]=Regex.Matches(m.Groups[2].Value,@"<EffectArray value=""(\w+)""").Cast<Match>().Select(x=>x.Groups[1].Value).ToList();
        foreach(Match m in Regex.Matches(all,@"<CAbilEffectTarget id=""(\w+)""[^>]*>(.*?)</CAbilEffectTarget>",RegexOptions.Singleline)) {
            var e=Regex.Match(m.Groups[2].Value,@"<Effect index=""0"" value=""(\w+)""");if(!e.Success)continue;
            var effects=sets.ContainsKey(e.Groups[1].Value)?sets[e.Groups[1].Value]:new List<string>{e.Groups[1].Value};
            var r=effects.Where(gains.ContainsKey).SelectMany(x=>gains[x]).ToList();if(r.Count==0)continue;
            list.RemoveAll(x=>x.Item1==m.Groups[1].Value);
            foreach(var g in r)list.Add(Tuple.Create(m.Groups[1].Value,g.Item1,g.Item2));
        }
        list.RemoveAll(x=>PaidByScript(script,x.Item1));
        return list;
    }

    // Automatic two-faction on a map without a second human slot (Terran missions; nothing in the map is prepared for it):
    // - Income: what either player harvests (the "collected" totals) is shared half and half. Resources are whole numbers, so the
    //   odd unit is carried per player and resource: trips of 5 go 3/2, then 2/3.
    // - Start: once the opening scene is over, every other starting unit of each type that uses supply goes to the guest. Not
    //   heroes, structures and units the script refers to (UnitFromId, unit globals).
    // - Supply made and limit are raised to player 1's; once player 1 has a base, the guest gets half of what its buildings cost.
    // - Bases: each player has one in the same spot and sees only their own (CoopBase*).
    // - While the guest owns no unit (hero missions, opening scene, army lost) player 1's units are shared (CoopAutoAlliance).
    static string Auto(string s,string guest) {
        var ids=Regex.Matches(s,@"\bUnitFromId\((\d+)\)").Cast<Match>().Select(m=>m.Groups[1].Value).Distinct().ToList();
        var refs=new StringBuilder();
        foreach(var id in ids)refs.Append("    if (u == UnitFromId("+id+")) { return true; }\n");
        foreach(Match m in Regex.Matches(s,@"^unit (gv_\w+)(?: = [^;]*)?;",RegexOptions.Multiline))refs.Append("    if (u == "+m.Groups[1].Value+") { return true; }\n");
        foreach(Match m in Regex.Matches(s,@"^unit\[([\w ()+]+)\] (gv_\w+);",RegexOptions.Multiline))
            refs.Append("    i = 0;\n    while (i < "+m.Groups[1].Value+") { if (u == "+m.Groups[2].Value+"[i]) { return true; } i += 1; }\n");
        bool test=Environment.GetEnvironmentVariable("SC2_COOP_TEST_AUTO")=="1";
        string code=@"unitgroup coopAutoCargo;
unit[32] coopBase1;
unit[32] coopBaseG;
bool[32] coopBaseApart;
string[64] coopBaseState;
int coopBaseCount;
int[4] coopIncomeSeen;
int[4] coopIncomeOwed;
int[4] coopIncomeDelta;
int coopIncomeEvents;
int CoopIncomeIndex(int player, int prop) {
    if (player == 1) { return prop; }
    return prop + 2;
}
void CoopIncomeSeen() {
    coopIncomeSeen[0] = PlayerGetPropertyInt(1, c_playerPropMineralsCollected);
    coopIncomeSeen[1] = PlayerGetPropertyInt(1, c_playerPropVespeneCollected);
    coopIncomeSeen[2] = PlayerGetPropertyInt($G, c_playerPropMineralsCollected);
    coopIncomeSeen[3] = PlayerGetPropertyInt($G, c_playerPropVespeneCollected);
}
void CoopIncomePay(int player, int other, int prop) {
    int i = CoopIncomeIndex(player, prop);
    int pay;
    coopIncomeOwed[i] += coopIncomeDelta[i];
    pay = MinI(coopIncomeOwed[i] / 2, PlayerGetPropertyInt(player, prop));
    if (pay <= 0) { return; }
    coopIncomeOwed[i] -= pay * 2;
    PlayerModifyPropertyInt(player, prop, c_playerPropOperSubtract, pay);
    PlayerModifyPropertyInt(other, prop, c_playerPropOperAdd, pay);
}
// Every gain is read before any is paid, and the totals are read again afterwards, so a payment never counts as a gain.
void CoopIncomeShare() {
    coopIncomeDelta[0] = MaxI(0, PlayerGetPropertyInt(1, c_playerPropMineralsCollected) - coopIncomeSeen[0]);
    coopIncomeDelta[1] = MaxI(0, PlayerGetPropertyInt(1, c_playerPropVespeneCollected) - coopIncomeSeen[1]);
    coopIncomeDelta[2] = MaxI(0, PlayerGetPropertyInt($G, c_playerPropMineralsCollected) - coopIncomeSeen[2]);
    coopIncomeDelta[3] = MaxI(0, PlayerGetPropertyInt($G, c_playerPropVespeneCollected) - coopIncomeSeen[3]);
    CoopIncomePay(1, $G, c_playerPropMinerals);
    CoopIncomePay(1, $G, c_playerPropVespene);
    CoopIncomePay($G, 1, c_playerPropMinerals);
    CoopIncomePay($G, 1, c_playerPropVespene);
    CoopIncomeSeen();
}
bool CoopIncomeTrigger(bool testConds, bool runActions) {
    if (runActions) { coopIncomeEvents += 1; CoopIncomeShare(); }
    return true;
}
bool CoopAutoReferenced(unit u) {
    int i;
$REFS    return false;
}
unitgroup CoopAutoUnits(int player) {
    return UnitGroup(null, player, RegionEntireMap(), UnitFilter(0, 0, (1 << c_targetFilterMissile), (1 << (c_targetFilterDead - 32)) | (1 << (c_targetFilterHidden - 32))), 0);
}
// The guest controls player 1's units only while it has none of its own.
int CoopAutoAlliance() {
    if (UnitGroupCount(CoopAutoUnits($G), c_unitCountAlive) == 0) { return libNtve_ge_AllianceSetting_AllyWithSharedVisionControlAndSpending; }
    return libNtve_ge_AllianceSetting_AllyWithSharedVision;
}
void CoopAutoSupply() {
    int more = PlayerGetPropertyInt(1, c_playerPropSuppliesMade) - PlayerGetPropertyInt($G, c_playerPropSuppliesMade);
    PlayerModifyPropertyInt($G, c_playerPropSuppliesLimit, c_playerPropOperSetTo, PlayerGetPropertyInt(1, c_playerPropSuppliesLimit));
    if (more > 0) { PlayerModifyPropertyInt($G, c_playerPropSuppliesMade, c_playerPropOperAdd, more); }
}
// Sends a worker to the nearest minerals, like a right-click on them.
void CoopAutoGather(unit u) {
    unitgroup g = UnitGroupSearch(null, c_playerAny, UnitGetPosition(u), 20.0, UnitFilter((1 << c_targetFilterRawResource), 0, 0, (1 << (c_targetFilterDead - 32)) | (1 << (c_targetFilterHidden - 32))), 0);
    unit m;
    int i = 1;
    unit best = null;
    while (i <= UnitGroupCount(g, c_unitCountAll)) {
        m = UnitGroupUnit(g, i);
        i += 1;
        // Geysers count as raw resources too.
        if (CatalogFieldValueGet(c_gameCatalogUnit, UnitGetType(m), ""ResourceType"", c_playerAny) == ""Vespene"") { continue; }
        if (best == null || DistanceBetweenPoints(UnitGetPosition(m), UnitGetPosition(u)) < DistanceBetweenPoints(UnitGetPosition(best), UnitGetPosition(u))) { best = m; }
    }
    if (best != null) { UnitIssueOrder(u, OrderTargetingUnit(AbilityCommand(""smart"", 0), best), c_orderQueueReplace); }
}
// A change of owner stops the unit (workers stood idle, 2026-11-29): it gets its order back.
void CoopAutoGive(unit u) {
    order o = null;
    if (UnitOrderCount(u) > 0) { o = UnitOrder(u, 0); }
    UnitSetOwner(u, $G, true);
    if (o != null) {
        OrderSetPlayer(o, $G);
        UnitIssueOrder(u, o, c_orderQueueReplace);
    }
    if (UnitTypeTestFlag(UnitGetType(u), c_unitFlagWorker) && UnitOrderCount(u) == 0) { CoopAutoGather(u); }
}
// Every other unit, type by type; the turn carries over from one type to the next, so odd ones even out.
void CoopAutoSplit(unitgroup g) {
    unitgroup done = UnitGroupEmpty();
    int n = UnitGroupCount(g, c_unitCountAll);
    int i = 1;
    int j;
    string type;
    unit u;
    while (i <= n) {
        u = UnitGroupUnit(g, i);
        type = UnitGetType(u);
        j = i;
        i += 1;
        if (UnitGroupHasUnit(done, u)) { continue; }
        if (UnitTypeTestAttribute(type, c_unitAttributeHeroic) || UnitTypeTestAttribute(type, c_unitAttributeStructure)) { continue; }
        if (UnitTypeGetProperty(type, c_unitPropSuppliesUsed) <= 0.0) { continue; }
        while (j <= n) {
            u = UnitGroupUnit(g, j);
            j += 1;
            if (UnitGetType(u) != type) { continue; }
            UnitGroupAdd(done, u);
            if (CoopAutoReferenced(u)) { continue; }
            if (coopAutoGive) { CoopAutoGive(u); }
            coopAutoGive = !coopAutoGive;
        }
    }
}
// Workers return cargo only to their own player's base, whatever the alliance (all eleven aspects tried, 2026-11-29). So each
// base has a twin of the other player's in the same spot, and each player sees only their own. Finished drop-off structures,
// whoever owns them, whenever they appear. One destroyed takes the other along. While one has been lifted off elsewhere, both
// show and are on their own.
bool CoopBaseIs(unit u) {
    string type = UnitGetType(u);
    if (!UnitTypeTestAttribute(type, c_unitAttributeStructure) || UnitTestState(u, c_unitStateUnderConstruction)) { return false; }
    return CatalogFieldValueGet(c_gameCatalogUnit, type, ""ResourceDropOff[Minerals]"", c_playerAny) == ""1"";
}
bool CoopBaseKnown(unit u) {
    int i = 0;
    while (i < coopBaseCount) {
        if (coopBase1[i] == u || coopBaseG[i] == u) { return true; }
        i += 1;
    }
    return false;
}
// A morph or lift-off replaces the model, so the message goes out again whenever the type changes.
void CoopBaseShow(int slot, unit u, bool hide) {
    string state = UnitGetType(u);
    if (hide) { state = state + ""/hidden""; }
    if (coopBaseState[slot] == state) { return; }
    coopBaseState[slot] = state;
    if (hide) { libNtve_gf_SendActorMessageToUnit(u, ""SetFilter Ally""); }
    else { libNtve_gf_SendActorMessageToUnit(u, ""ClearFilter""); }
}
void CoopBaseFind(int player, int other) {
    unitgroup g = CoopAutoUnits(player);
    int n = UnitGroupCount(g, c_unitCountAll);
    int i = 1;
    unit u;
    unit twin;
    while (i <= n) {
        u = UnitGroupUnit(g, i);
        i += 1;
        if (coopBaseCount >= 32) { return; }
        if (!CoopBaseIs(u) || CoopBaseKnown(u)) { continue; }
        UnitCreate(1, UnitGetType(u), c_unitCreateIgnorePlacement | c_unitCreateIgnoreBirth, other, UnitGetPosition(u), UnitGetFacing(u));
        twin = UnitLastCreated();
        if (twin == null) { continue; }
        UnitSetPropertyFixed(twin, c_unitPropLifePercent, UnitGetPropertyFixed(u, c_unitPropLifePercent, c_unitPropCurrent));
        if (player == 1) { coopBase1[coopBaseCount] = u; coopBaseG[coopBaseCount] = twin; }
        else { coopBase1[coopBaseCount] = twin; coopBaseG[coopBaseCount] = u; }
        coopBaseCount += 1;
    }
}
void CoopBaseTick() {
    int i = 0;
    bool same;
    CoopBaseFind(1, $G);
    CoopBaseFind($G, 1);
    while (i < coopBaseCount) {
        if (UnitIsAlive(coopBase1[i]) && UnitIsAlive(coopBaseG[i])) {
            same = DistanceBetweenPoints(UnitGetPosition(coopBase1[i]), UnitGetPosition(coopBaseG[i])) < 0.5;
            coopBaseApart[i] = !same;
            CoopBaseShow(i * 2, coopBase1[i], same);
            CoopBaseShow(i * 2 + 1, coopBaseG[i], same);
        } else {
            if (!coopBaseApart[i]) {
                if (UnitIsAlive(coopBase1[i])) { UnitKill(coopBase1[i]); }
                if (UnitIsAlive(coopBaseG[i])) { UnitKill(coopBaseG[i]); }
            }
        }
        i += 1;
    }
}
// Starting units that come by dropship (THanson01, TTychus02): in a transport at the split, dealt out as they leave it.
void CoopAutoCargo() {
    unitgroup out = UnitGroupEmpty();
    int n;
    int i = 1;
    unit u;
    if (coopAutoCargo == null) { return; }
    n = UnitGroupCount(coopAutoCargo, c_unitCountAll);
    while (i <= n) {
        u = UnitGroupUnit(coopAutoCargo, i);
        if (UnitIsAlive(u) && UnitGetOwner(u) == 1 && !UnitTestState(u, c_unitStateInsideTransport)) { UnitGroupAdd(out, u); }
        i += 1;
    }
    if (UnitGroupCount(out, c_unitCountAll) == 0) { return; }
    UnitGroupRemoveUnitGroup(coopAutoCargo, out);
    CoopAutoSplit(out);
    coopAutoSettled = 0;
}
void CoopAutoCargoFind() {
    unitgroup g = UnitGroup(null, 1, RegionEntireMap(), UnitFilter(0, 0, 0, 0), 0);
    int n = UnitGroupCount(g, c_unitCountAll);
    int i = 1;
    coopAutoCargo = UnitGroupEmpty();
    while (i <= n) {
        if (UnitTestState(UnitGroupUnit(g, i), c_unitStateInsideTransport)) { UnitGroupAdd(coopAutoCargo, UnitGroupUnit(g, i)); }
        i += 1;
    }
}
// Half of what player 1's finished buildings cost (not bases: the guest has those as well).
bool CoopAutoBudget() {
    unitgroup g = CoopAutoUnits(1);
    int minerals = 0;
    int gas = 0;
    int found = 0;
    int i = 1;
    string type;
    while (i <= UnitGroupCount(g, c_unitCountAll)) {
        type = UnitGetType(UnitGroupUnit(g, i));
        if (UnitTypeTestAttribute(type, c_unitAttributeStructure) && !UnitTestState(UnitGroupUnit(g, i), c_unitStateUnderConstruction)) {
            found += 1;
            if (!CoopBaseIs(UnitGroupUnit(g, i))) {
                minerals += UnitTypeGetCost(type, c_unitCostMinerals);
                gas += UnitTypeGetCost(type, c_unitCostVespene);
            }
        }
        i += 1;
    }
    if (found == 0) { return false; }
    coopAutoBase += 1;
    // A second later, in case the mission hands the base over in parts.
    if (coopAutoBase < 2) { return true; }
    CoopAutoSupply();
    CoopIncomeShare();
    PlayerModifyPropertyInt($G, c_playerPropMinerals, c_playerPropOperAdd, minerals / 2);
    PlayerModifyPropertyInt($G, c_playerPropVespene, c_playerPropOperAdd, gas / 2);
    CoopIncomeSeen();
    return true;
}
// Workers still idle after the split: to the minerals and, one second later, to the guest's base (a worker handed over with
// cargo ignores the minerals until it has returned it).
void CoopAutoSettle() {
    unitgroup g = CoopAutoUnits($G);
    int i = 1;
    int j;
    unit u;
    while (i <= UnitGroupCount(g, c_unitCountAll)) {
        u = UnitGroupUnit(g, i);
        i += 1;
        if (!UnitTypeTestFlag(UnitGetType(u), c_unitFlagWorker) || UnitOrderCount(u) > 0) { continue; }
        if (ModI(coopAutoSettled, 2) == 1) { CoopAutoGather(u); continue; }
        j = 0;
        while (j < coopBaseCount) {
            if (UnitIsAlive(coopBaseG[j]) && DistanceBetweenPoints(UnitGetPosition(coopBaseG[j]), UnitGetPosition(u)) < 20.0) {
                UnitIssueOrder(u, OrderTargetingUnit(AbilityCommand(""smart"", 0), coopBaseG[j]), c_orderQueueReplace);
            }
            j += 1;
        }
    }
}
void CoopAutoTick() {
    CoopIncomeShare();
    if (gv_inCinematic) { coopAutoCalm = 0; return; }
    coopAutoCalm += 1;
    if (coopAutoCalm < 2) { return; }
    CoopBaseTick();
    // The supply a second after the split: a twin's supply only counts once the game has placed it.
    if (coopAutoDone && !coopAutoSupplied) { coopAutoSupplied = true; CoopAutoSupply(); }
    if (coopAutoDone) { CoopAutoCargo(); }
    if (coopAutoDone && coopAutoSettled < 10) { coopAutoSettled += 1; CoopAutoSettle(); }
    if (!coopAutoDone) {
        coopAutoDone = true;
        coopSepLive = true;
        CoopAutoCargoFind();
        CoopAutoSplit(CoopAutoUnits(1));
    }
    if (coopAutoBase < 2) { CoopAutoBudget(); }
}
$TEST
void CoopAutoStart() {
    trigger t = TriggerCreate(""CoopIncomeTrigger"");
    CoopIncomeSeen();
    TriggerAddEventPlayerPropChange(t, 1, c_playerPropMineralsCollected);
    TriggerAddEventPlayerPropChange(t, 1, c_playerPropVespeneCollected);
    TriggerAddEventPlayerPropChange(t, $G, c_playerPropMineralsCollected);
    TriggerAddEventPlayerPropChange(t, $G, c_playerPropVespeneCollected);
$TSTART}
";
        // Test (SC2_COOP_TEST_AUTO=1): both players' resources, supply and units every 5 s in the CoopMission bank (AutoN
        // sections); at report 4 facts about the engine: what a trigger's minerals and a new depot do to the totals.
        string t=@"int coopAutoN;
int CoopAutoIdle(int player) {
    unitgroup g = CoopAutoUnits(player);
    int i = 1;
    int n = 0;
    while (i <= UnitGroupCount(g, c_unitCountAll)) {
        if (UnitTypeTestFlag(UnitGetType(UnitGroupUnit(g, i)), c_unitFlagWorker) && UnitOrderCount(UnitGroupUnit(g, i)) == 0) { n += 1; }
        i += 1;
    }
    return n;
}
string CoopAutoList(int player) {
    unitgroup g = CoopAutoUnits(player);
    int i = 1;
    string r = """";
    while (i <= UnitGroupCount(g, c_unitCountAll) && i <= 40) { r = r + UnitGetType(UnitGroupUnit(g, i)) + "" ""; i += 1; }
    return r;
}
string CoopAutoState(int player) {
    return ""min "" + IntToString(PlayerGetPropertyInt(player, c_playerPropMinerals)) + "" gas "" + IntToString(PlayerGetPropertyInt(player, c_playerPropVespene)) + "" collected "" + IntToString(PlayerGetPropertyInt(player, c_playerPropMineralsCollected)) + ""/"" + IntToString(PlayerGetPropertyInt(player, c_playerPropVespeneCollected)) + "" supply "" + IntToString(PlayerGetPropertyInt(player, c_playerPropSuppliesUsed)) + ""/"" + IntToString(PlayerGetPropertyInt(player, c_playerPropSuppliesMade)) + "" limit "" + IntToString(PlayerGetPropertyInt(player, c_playerPropSuppliesLimit)) + "" idle "" + IntToString(CoopAutoIdle(player));
}
string CoopAutoTech(int player) {
    int i = 1;
    int n = CatalogEntryCount(c_gameCatalogUpgrade);
    string r = ""up:"";
    string id;
    while (i <= n) {
        id = CatalogEntryGet(c_gameCatalogUpgrade, i);
        if (TechTreeUpgradeCount(player, id, c_techCountCompleteOnly) > 0) { r = r + "" "" + id; }
        i += 1;
    }
    r = r + "" train:"";
    i = 0;
    while (i <= 30) {
        if (TechTreeAbilityIsAllowed(player, AbilityCommand(""BarracksTrain"", i))) { r = r + "" b"" + IntToString(i); }
        if (TechTreeAbilityIsAllowed(player, AbilityCommand(""FactoryTrain"", i))) { r = r + "" f"" + IntToString(i); }
        if (TechTreeAbilityIsAllowed(player, AbilityCommand(""StarportTrain"", i))) { r = r + "" s"" + IntToString(i); }
        if (TechTreeAbilityIsAllowed(player, AbilityCommand(""TerranBuild"", i))) { r = r + "" t"" + IntToString(i); }
        i += 1;
    }
    return r;
}
bool CoopAutoTest(bool testConds, bool runActions) {
    bank b = BankLoad(""CoopMission"", 1);
    string sec;
    unit u;
    coopAutoN += 1;
    sec = ""Auto"" + IntToString(coopAutoN);
    BankValueSetFromString(b, sec, ""p1"", CoopAutoState(1));
    BankValueSetFromString(b, sec, ""guest"", CoopAutoState($G));
    BankValueSetFromString(b, sec, ""units1"", CoopAutoList(1));
    BankValueSetFromString(b, sec, ""unitsG"", CoopAutoList($G));
    BankValueSetFromInt(b, sec, ""events"", coopIncomeEvents);
    BankValueSetFromInt(b, sec, ""base"", coopAutoBase);
    BankValueSetFromFlag(b, sec, ""split"", coopAutoDone);
    if (coopAutoCargo != null) { BankValueSetFromInt(b, sec, ""cargo"", UnitGroupCount(coopAutoCargo, c_unitCountAlive)); }
    BankValueSetFromInt(b, sec, ""bases"", coopBaseCount);
    BankValueSetFromString(b, sec, ""owed"", IntToString(coopIncomeOwed[0]) + "" "" + IntToString(coopIncomeOwed[2]));
    if (coopAutoN == 3) {
        BankValueSetFromString(b, sec, ""tech1"", CoopAutoTech(1));
        BankValueSetFromString(b, sec, ""techG"", CoopAutoTech($G));
    }
    if (coopAutoN == 4) {
        BankValueSetFromString(b, sec, ""allow"", ""marauder 1/"" + IntToString(TechTreeUnitCount(1, ""Marauder"", c_techCountCompleteOnly)));
        BankValueSetFromFlag(b, sec, ""allowed1_Marauder"", TechTreeUnitIsAllowed(1, ""Marauder""));
        BankValueSetFromFlag(b, sec, ""allowedG_Marauder"", TechTreeUnitIsAllowed($G, ""Marauder""));
        BankValueSetFromFlag(b, sec, ""allowed1_Zeus"", TechTreeUnitIsAllowed(1, ""Zeus""));
        BankValueSetFromFlag(b, sec, ""allowedG_Zeus"", TechTreeUnitIsAllowed($G, ""Zeus""));
        BankValueSetFromFlag(b, sec, ""allowed1_TechLab"", TechTreeUnitIsAllowed(1, ""TechLab""));
        BankValueSetFromFlag(b, sec, ""allowedG_TechLab"", TechTreeUnitIsAllowed($G, ""TechLab""));
        BankValueSetFromFlag(b, sec, ""allowed1_TaurenSpaceMarine"", TechTreeUnitIsAllowed(1, ""TaurenSpaceMarine""));
        BankValueSetFromFlag(b, sec, ""allowedG_TaurenSpaceMarine"", TechTreeUnitIsAllowed($G, ""TaurenSpaceMarine""));
        BankValueSetFromFlag(b, sec, ""allowed1_Thor"", TechTreeUnitIsAllowed(1, ""Thor""));
        BankValueSetFromFlag(b, sec, ""allowedG_Thor"", TechTreeUnitIsAllowed($G, ""Thor""));
        BankValueSetFromInt(b, sec, ""collected_before"", PlayerGetPropertyInt($G, c_playerPropMineralsCollected));
        PlayerModifyPropertyInt($G, c_playerPropMinerals, c_playerPropOperAdd, 1000);
        BankValueSetFromInt(b, sec, ""collected_after_add"", PlayerGetPropertyInt($G, c_playerPropMineralsCollected));
        PlayerModifyPropertyInt($G, c_playerPropMinerals, c_playerPropOperSubtract, 1000);
        BankValueSetFromInt(b, sec, ""made_before"", PlayerGetPropertyInt($G, c_playerPropSuppliesMade));
        UnitCreate(1, ""SupplyDepot"", c_unitCreateIgnorePlacement, $G, CameraGetTarget(1), 270.0);
        u = UnitLastCreated();
        Wait(0.5, c_timeGame);
        BankValueSetFromInt(b, sec, ""made_depot"", PlayerGetPropertyInt($G, c_playerPropSuppliesMade));
        UnitRemove(u);
        Wait(0.5, c_timeGame);
        BankValueSetFromInt(b, sec, ""made_gone"", PlayerGetPropertyInt($G, c_playerPropSuppliesMade));
    }
    if (coopAutoN == 8) {
        u = UnitGroupUnit(UnitGroup(""PalletMinerals"", c_playerAny, RegionEntireMap(), UnitFilter(0, 0, 0, 0), 1), 1);
        if (u != null) {
            BankValueSetFromString(b, sec, ""pallet_before1"", CoopAutoState(1));
            BankValueSetFromString(b, sec, ""pallet_beforeG"", CoopAutoState($G));
            UnitCreate(1, ""Marine"", c_unitCreateIgnorePlacement, $G, UnitGetPosition(u), 270.0);
            Wait(3.0, c_timeGame);
            BankValueSetFromString(b, sec, ""pallet_after1"", CoopAutoState(1));
            BankValueSetFromString(b, sec, ""pallet_afterG"", CoopAutoState($G));
            BankValueSetFromFlag(b, sec, ""pallet_gone"", !UnitIsAlive(u));
        }
    }
    BankSave(b);
    return true;
}";
        return code.Replace("$TEST",test?t:"").Replace("$TSTART",test?"    TriggerAddEventTimePeriodic(TriggerCreate(\"CoopAutoTest\"), 5.0, c_timeGame);\n":"")
            .Replace("$REFS",refs.ToString()).Replace("$G",guest).Replace("\r\n","\n");
    }

    // decls go before the mission script (globals and prototypes, so the mission can call the wrappers), body after it (the
    // wrappers read mission globals such as gv_inCinematic, which must be declared first: a reference to a later global
    // makes the whole map script fail to load, silently).
    public static string Apply(string s,int guestSlot,bool authored,bool kit,SeparateOptions options,List<Tuple<string,int,int>> pickups,string modUnlocks,out string decls,out string body) {
        string code;s=Apply(s,guestSlot,authored,kit,options,pickups??new List<Tuple<string,int,int>>(),modUnlocks,out code);
        var d=new StringBuilder();
        foreach(var line in code.Split('\n')) {
            if(Regex.IsMatch(line,@"^(const )?\w+ \w+ = [^;]*;$"))d.Append(line).Append('\n');
            var f=Regex.Match(line,@"^(\w+ Coop\w+\([^)]*\)) \{");if(f.Success)d.Append(f.Groups[1].Value).Append(";\n");
        }
        decls=d.ToString();
        body=string.Join("\n",code.Split('\n').Where(l=>!Regex.IsMatch(l,@"^(const )?\w+ \w+ = [^;]*;$")));
        return s;
    }
    static string Apply(string s,int guestSlot,bool authored,bool kit,SeparateOptions options,List<Tuple<string,int,int>> pickups,string modUnlocks,out string code) {
        options=options??new SeparateOptions();string guest=guestSlot.ToString();
        var p1=Names(s,1);var mine=Names(s,guestSlot);
        string P1="(?:"+string.Join("|",p1.Select(Regex.Escape))+")",G="(?:"+string.Join("|",mine.Select(Regex.Escape))+")";
        int groups=0,owners=0,mirrored=0,given=0,vision=0;
        // A map that already counts the guest's units (UnitGroup(..., guest, ...) somewhere) does its own counting.
        bool ownCounts=authored&&Regex.IsMatch(s,@"\bUnitGroup\([^;]*,\s*"+G+@"\s*,");
        if(!ownCounts) {
            s=Regex.Replace(s,@"\bUnitGroup\(([^,;()]*),\s*"+P1+@"\s*,",m=>{groups++;return "CoopUnitGroupBoth("+m.Groups[1].Value+", ";});
            s=Regex.Replace(s,@"\bUnitGetOwner\(((?:[^()]|\([^()]*\))*)\)\s*(==|!=)\s*"+P1+@"\b",
                m=>{owners++;return (m.Groups[2].Value=="!="?"!":"")+"CoopHostSide(UnitGetOwner("+m.Groups[1].Value+"))";});
        }
        // A map made for co-op may already give the guest's slot its own tech, money or units (WoL+: TechTree*(14, ...),
        // PlayerModifyPropertyInt(gv_pLAYER_02_COOP, ...), its library's shared income). Mirroring player 1's on top doubled them,
        // so each kind the map handles for the guest anywhere is left to the map (2026-10-25).
        bool ownTech=authored&&Regex.IsMatch(s,@"\bTechTree\w+\(\s*"+G+@"\s*,");
        bool ownMoney=authored&&Regex.IsMatch(s,@"\bPlayerModifyProperty\w+\(\s*"+G+@"\s*,");
        bool ownUnits=authored&&Regex.IsMatch(s,@"\b(?:UnitCreate\([^;]*?,\s*"+G+@"\s*,|(?:UnitSetOwner|libNtve_gf_RescueUnit)\([^,;]*,\s*"+G+@"\s*,|libNtve_gf_CreateUnits\w*\([^;]*?,\s*"+G+@"\s*,)");
        var mirroredNow=Mirrored.Where(c=>ownTech?!c[0].StartsWith("TechTree"):true).Where(c=>ownMoney?!c[0].StartsWith("PlayerModifyProperty"):true).ToList();
        if(mirroredNow.Count>0)s=Regex.Replace(s,@"\b("+string.Join("|",mirroredNow.Select(c=>c[0]))+@")\(",m=>{mirrored++;return "CoopMirror"+m.Groups[1].Value+"(";});
        if(!ownMoney)s=Regex.Replace(s,@"\bPlayerModifyPropertyInt\(",m=>{mirrored++;return "CoopMoneyInt(";});
        if(!ownUnits) {
            s=Calls(s,"UnitSetOwner",3,1,p1,a=>"CoopGiveUnit("+a[0]+", "+a[2]+")",ref given);
            s=Calls(s,"UnitCreate",6,3,p1,a=>"CoopUnitCreate("+a[0]+", "+a[1]+", "+a[2]+", "+a[4]+", "+a[5]+")",ref given);
            s=Calls(s,"libNtve_gf_CreateUnitsAtPoint2",5,3,p1,a=>"CoopCreateAtPoint2("+a[0]+", "+a[1]+", "+a[2]+", "+a[4]+")",ref given);
            s=Calls(s,"libNtve_gf_CreateUnitsWithDefaultFacing",5,3,p1,a=>"CoopCreateDefaultFacing("+a[0]+", "+a[1]+", "+a[2]+", "+a[4]+")",ref given);
            s=Calls(s,"libNtve_gf_RescueUnit",3,1,p1,a=>"CoopRescueUnit("+a[0]+", "+a[2]+")",ref given);
        }
        s=Calls(s,"libNtve_gf_ShareVisionofUnit",3,2,p1,a=>"CoopShareVision("+a[0]+", "+a[1]+")",ref vision);
        // Resource pickups (Kit's campaign library pays whoever picked the cache up): the other player gets the same, or half each.
        int caches=0;if(!ownMoney)s=Regex.Replace(s,@"\blibCamp_gf_DestroyCacheAndGivePlayerResources\(",m=>{caches++;return "CoopCacheResources(";});
        if(ownMoney)pickups=new List<Tuple<string,int,int>>();

        // Campaign tech (unlocks, armory, research, mercenaries): Blizzard's library applies player 1's when the mission loads;
        // the guest gets the same right after, before the mission's own tech rules run.
        int loads=0,enables=0;
        if(!kit&&!ownTech) {
            s=Regex.Replace(s,@"\blibCamp_gf_(LoadCampaignData|PurchaseStorymodeTech)\(",m=>{loads++;return "Coop"+m.Groups[1].Value+"(";});
            s=Calls(s,"libCamp_gf_EnableCampaignTechUnit",3,2,p1,a=>"CoopEnableTechUnit("+a[0]+", "+a[1]+")",ref enables);
        }
        int units=Array.IndexOf(SeparateOptions.UnitChoices,SeparateOptions.Clean(options.Units,SeparateOptions.UnitChoices));
        int money=Array.IndexOf(SeparateOptions.MoneyChoices,SeparateOptions.Clean(options.Money,SeparateOptions.MoneyChoices));
        var sb=new StringBuilder("// Co-op separate armies (SeparateArmies.cs)\n");
        bool own=CampaignMaps.OwnUpgrades&&!ownTech;string applyGuest=own?"CoopOwnApply();":"libCamp_gf_ApplyCampaignTech("+guest+");";
        if(own)sb.Append(SeparateUpgrades.Code(kit,guest,modUnlocks));
        sb.Append("const int coopSepUnits = "+units+";\nconst int coopSepMoney = "+money+";\nbool coopSepLive = false;\nbool coopSepPanned = false;\nint coopSepNext = "+guest+";\n");
        if(!authored)sb.Append("bool coopAutoDone = false;\nbool coopAutoSupplied = false;\nbool coopAutoGive = false;\nint coopAutoSettled = 0;\nint coopAutoCalm = 0;\nint coopAutoBase = 0;\n"+Auto(s,guest));
        sb.Append("bool CoopHostSide(int player) { return player == 1 || player == "+guest+"; }\n");
        sb.Append("unitgroup CoopUnitGroupBoth(string type, region r, unitfilter f, int max) {\n"+
            "    unitgroup g = UnitGroup(type, 1, r, f, max);\n"+
            "    unitgroup h = UnitGroup(type, "+guest+", r, f, max);\n"+
            "    int i = 1;\n"+
            "    while (i <= UnitGroupCount(h, c_unitCountAll)) { UnitGroupAdd(g, UnitGroupUnit(h, i)); i += 1; }\n"+
            "    return g;\n}\n");
        foreach(var c in Mirrored)
            sb.Append("void CoopMirror"+c[0]+"(int player, "+c[1]+") {\n    "+c[0]+"(player, "+c[2]+");\n    if (player == 1) { "+c[0]+"("+guest+", "+c[2]+"); }\n}\n");
        if(loads>0)sb.Append("void CoopLoadCampaignData(int map) {\n    libCamp_gf_LoadCampaignData(map);\n    "+(own?"CoopOwnTech();":applyGuest)+"\n}\n"+
            // Buys the test-mode tech (a mission started on its own), then runs the mission's tech rules: again for the guest.
            "void CoopPurchaseStorymodeTech() {\n    libCamp_gf_PurchaseStorymodeTech();\n    if (GameIsTransitionMap()) { return; }\n"+
            "    "+applyGuest+"\n    if (libCamp_gv_tS_TechLimitsCallback != null) { TriggerExecute(libCamp_gv_tS_TechLimitsCallback, true, true); }\n}\n");
        if(enables>0)sb.Append("void CoopEnableTechUnit(bool on, int unitGroup) {\n    libCamp_gf_EnableCampaignTechUnit(on, unitGroup, 1);\n    libCamp_gf_EnableCampaignTechUnit(on, unitGroup, "+guest+");\n}\n");
        // Money: mirrored, except mission income once under way in split mode (half each, the odd one to player 1).
        sb.Append("void CoopMoneyInt(int player, int prop, int oper, int value) {\n"+
            "    int half = value / 2;\n"+
            "    if (player != 1) { PlayerModifyPropertyInt(player, prop, oper, value); return; }\n"+
            (authored?"":"    CoopIncomeShare();\n")+
            "    if (coopSepMoney == 1 && coopSepLive && oper == c_playerPropOperAdd && value > 0 && (prop == c_playerPropMinerals || prop == c_playerPropVespene)) {\n"+
            "        PlayerModifyPropertyInt(1, prop, oper, value - half);\n"+
            "        PlayerModifyPropertyInt("+guest+", prop, oper, half);\n"+
            (authored?"":"        CoopIncomeSeen();\n")+
            "        return;\n"+
            "    }\n"+
            "    PlayerModifyPropertyInt(1, prop, oper, value);\n"+
            "    PlayerModifyPropertyInt("+guest+", prop, oper, value);\n"+
            (authored?"":"    CoopIncomeSeen();\n")+"}\n");
        // Who gets a unit the mission gives player 1. Before the mission is under way (opening scene), during cinematics and for
        // heroes: player 1. -1 = both.
        sb.Append("int CoopRecipient(string type, point p) {\n"+
            "    unit a;\n    unit b;\n    int r;\n"+
            "    if (!coopSepLive || gv_inCinematic || UnitTypeTestAttribute(type, c_unitAttributeHeroic)) { return 1; }\n"+
            "    if (coopSepUnits == 2) { return -1; }\n"+
            "    if (coopSepUnits == 1) { r = coopSepNext; if (r == 1) { coopSepNext = "+guest+"; } else { coopSepNext = 1; } return r; }\n"+
            "    a = UnitGroupClosestToPoint(UnitGroup(null, 1, RegionEntireMap(), UnitFilter(0, 0, (1 << c_targetFilterMissile), (1 << (c_targetFilterDead - 32)) | (1 << (c_targetFilterHidden - 32))), 0), p);\n"+
            "    b = UnitGroupClosestToPoint(UnitGroup(null, "+guest+", RegionEntireMap(), UnitFilter(0, 0, (1 << c_targetFilterMissile), (1 << (c_targetFilterDead - 32)) | (1 << (c_targetFilterHidden - 32))), 0), p);\n"+
            "    if (b == null) { return 1; }\n"+
            "    if (a == null) { return "+guest+"; }\n"+
            "    if (DistanceBetweenPoints(UnitGetPosition(b), p) < DistanceBetweenPoints(UnitGetPosition(a), p)) { return "+guest+"; }\n"+
            "    return 1;\n}\n");
        sb.Append("void CoopGiveUnit(unit u, bool changeColor) {\n"+
            "    int r = CoopRecipient(UnitGetType(u), UnitGetPosition(u));\n"+
            "    if (r == -1) {\n"+
            "        UnitSetOwner(u, 1, changeColor);\n"+
            "        UnitCreate(1, UnitGetType(u), 0, "+guest+", UnitGetPosition(u), UnitGetFacing(u));\n"+
            "        return;\n"+
            "    }\n"+
            "    UnitSetOwner(u, r, changeColor);\n}\n");
        // Rescues (libNtve_gf_RescueUnit: the stock "rescue" ownership change with its flash and sound).
        sb.Append("void CoopRescueUnit(unit u, bool changeColor) {\n"+
            "    int r = CoopRecipient(UnitGetType(u), UnitGetPosition(u));\n"+
            "    if (r == -1) {\n"+
            "        libNtve_gf_RescueUnit(u, 1, changeColor);\n"+
            "        UnitCreate(1, UnitGetType(u), 0, "+guest+", UnitGetPosition(u), UnitGetFacing(u));\n"+
            "        return;\n"+
            "    }\n"+
            "    libNtve_gf_RescueUnit(u, r, changeColor);\n}\n");
        // Resource caches: the picker gets them as before (floating text and all); the other player the same amount, or the two
        // split it. Resource ids equal the property ids (minerals 0, vespene 1).
        sb.Append("void CoopCacheResources(unit cache, int resource, int amount, int player) {\n"+
            "    int other = 1;\n"+
            "    int half = amount / 2;\n"+
            "    if (!CoopHostSide(player)) { libCamp_gf_DestroyCacheAndGivePlayerResources(cache, resource, amount, player); return; }\n"+
            "    if (player == 1) { other = "+guest+"; }\n"+
            "    if (coopSepMoney == 1) {\n"+
            "        libCamp_gf_DestroyCacheAndGivePlayerResources(cache, resource, amount - half, player);\n"+
            "        PlayerModifyPropertyInt(other, resource, c_playerPropOperAdd, half);\n"+
            "        return;\n"+
            "    }\n"+
            "    libCamp_gf_DestroyCacheAndGivePlayerResources(cache, resource, amount, player);\n"+
            "    PlayerModifyPropertyInt(other, resource, c_playerPropOperAdd, amount);\n}\n");
        // Unit creation: for "both" the guest's copy is made first, so the mission's UnitLastCreated() is player 1's as before.
        // The Natives create-units helpers are GUI actions without a result (void); UnitCreate returns the group.
        foreach(var c in new[]{
            new[]{"unitgroup","CoopUnitCreate","int count, string type, int flags, point p, fixed facing","UnitCreate(count, type, flags, {0}, p, facing)"},
            new[]{"void","CoopCreateAtPoint2","int count, string type, int flags, point p","libNtve_gf_CreateUnitsAtPoint2(count, type, flags, {0}, p)"},
            new[]{"void","CoopCreateDefaultFacing","int count, string type, int flags, point p","libNtve_gf_CreateUnitsWithDefaultFacing(count, type, flags, {0}, p)"}})
            sb.Append(c[0]+" "+c[1]+"("+c[2]+") {\n"+
                "    int r = CoopRecipient(type, p);\n"+
                "    if (r == -1) { "+string.Format(c[3],guest)+"; r = 1; }\n"+
                "    "+(c[0]=="void"?"":"return ")+string.Format(c[3],"r")+";\n}\n");
        sb.Append("void CoopShareVision(unit u, bool share) {\n"+
            "    libNtve_gf_ShareVisionofUnit(u, share, 1);\n"+
            "    libNtve_gf_ShareVisionofUnit(u, share, "+guest+");\n}\n");
        // Alliances with the other players are copied from player 1 by CoopSharedControlInit (both modes, every second).
        // Tech a mod's own library gave or took from player 1 at the start (RaptorX's upgrades, 2026-11-29; its triggers aren't in
        // the mission script). Only in the first seconds: what player 1 researches or unlocks later isn't copied.
        // Automatic missions also take away what the guest's slot starts with and player 1 doesn't have (2026-11-29: WoL@Kit's
        // tech setup gave the guest six upgrades more), once; on an authored map the second slot's own upgrades are the map's.
        string trim=authored?"":"        if (d < 0 && coopTechTicks == 2"+(own?" && !CoopOwn(\"coopOwn|u\" + id)":"")+") { TechTreeUpgradeAddLevel($G, id, d); }\n";
        if(!ownTech)sb.Append(@"int coopTechTicks = 0;
void CoopTechUpgrades() {
    int i = 1;
    int n = CatalogEntryCount(c_gameCatalogUpgrade);
    int d;
    string id;
    while (i <= n) {
        id = CatalogEntryGet(c_gameCatalogUpgrade, i);
        i += 1;
        d = TechTreeUpgradeCount(1, id, c_techCountCompleteOnly) - TechTreeUpgradeCount($G, id, c_techCountCompleteOnly);
        if (d > 0$U) { TechTreeUpgradeAddLevel($G, id, d); }
$T    }
}
void CoopTechAbilities() {
    int i = 1;
    int n = CatalogEntryCount(c_gameCatalogAbil);
    int j;
    int c;
    string id;
    bool allow;
    while (i <= n) {
        id = CatalogEntryGet(c_gameCatalogAbil, i);
        i += 1;
        c = CatalogEntryClass(c_gameCatalogAbil, id);
        if (c != c_classIdCAbilTrain && c != c_classIdCAbilBuild && c != c_classIdCAbilResearch) { continue; }
        j = 0;
        while (j < 30) {
            allow = TechTreeAbilityIsAllowed(1, AbilityCommand(id, j));
            if (TechTreeAbilityIsAllowed($G, AbilityCommand(id, j)) != allow$A) { TechTreeAbilityAllow($G, AbilityCommand(id, j), allow); }
            j += 1;
        }
    }
}
void CoopTechTick() {
    coopTechTicks += 1;
    if (coopTechTicks == 2 || coopTechTicks == 9) { CoopTechUpgrades(); }
    if (coopTechTicks == 3 || coopTechTicks == 10) { CoopTechAbilities(); }
}
".Replace("$T",trim).Replace("$G",guest).Replace("$U",own?" && !CoopOwn(\"coopOwn|u\" + id)":"").Replace("$A",own?" && !CoopOwn(CoopOwnAbil(id, j))":"").Replace("\r\n","\n"));
        // Once a second from CoopCampaignTick (from its second tick on): the mission is under way.
        sb.Append("void CoopSeparateTick() {\n"+
            (authored?"    coopSepLive = true;\n":"    CoopAutoTick();\n")+
            (ownTech?"":"    CoopTechTick();\n")+
            "    if (coopSepLive && !coopSepPanned && !gv_inCinematic) {\n"+
            "        coopSepPanned = true;\n"+
            "        if (UnitGroupCount(UnitGroup(null, "+guest+", RegionEntireMap(), UnitFilter(0, 0, 0, 0), 0), c_unitCountAlive) > 0) {\n"+
            "            CameraPan("+guest+", UnitGroupCenterOfGroup(UnitGroup(null, "+guest+", RegionEntireMap(), UnitFilter(0, 0, (1 << c_targetFilterMissile), 0), 0)), 0.0, -1.0, 10.0, false);\n"+
            "        }\n"+
            "    }\n}\n");
        // Pickups in game data (Pickups()): the picker already has the amount; the other player gets the same, or the picker
        // gives half of it to the other.
        sb.Append("void CoopPickupPay(int player, int other, int prop, int amount) {\n"+
            "    int half = amount / 2;\n"+
            "    if (coopSepMoney == 1) {\n"+
            "        PlayerModifyPropertyInt(player, prop, c_playerPropOperSubtract, half);\n"+
            "        PlayerModifyPropertyInt(other, prop, c_playerPropOperAdd, half);\n"+
            "        return;\n"+
            "    }\n"+
            "    PlayerModifyPropertyInt(other, prop, c_playerPropOperAdd, amount);\n}\n");
        sb.Append("bool CoopPickupUsed(bool testConds, bool runActions) {\n"+
            "    string e = AbilityCommandGetAbility(EventUnitAbility());\n"+
            "    int player = UnitGetOwner(EventUnitTargetUnit());\n"+
            "    int other = 1;\n"+
            "    if (!runActions || !CoopHostSide(player)) { return true; }\n"+
            "    if (player == 1) { other = "+guest+"; }\n");
        foreach(var p in pickups)sb.Append("    if (e == \""+p.Item1+"\") { CoopPickupPay(player, other, "+p.Item2+", "+p.Item3+"); }\n");
        sb.Append("    return true;\n}\n");
        // The mission ends with player 1's result (the libraries' GameOver is for player 1 only). The guest's own slot gets the
        // same result right after, so what the map does when a player leaves with a victory runs for the guest too, on the guest's
        // PC: e.g. WoL+ pays each player into their own bank (PlayerLeft with c_gameResultVictory, then BankSave). Before, the
        // launcher closed the guest's game first and the guest was never paid (2026-10-25).
        // Test (SC2_COOP_TEST_GUESTEND=1): the guest's own victory is recorded in the guest's CoopGuestEnd bank, the way a map's
        // per-player payout does it (BuildMission lists that bank for the guest's slot).
        if(Environment.GetEnvironmentVariable("SC2_COOP_TEST_GUESTEND")=="1")sb.Append("bool CoopGuestEndTest(bool testConds, bool runActions) {\n"+
            "    bank b;\n"+
            "    if (testConds && PlayerStatus(EventPlayer()) != c_playerStatusActive) { return false; }\n"+
            "    if (!runActions) { return true; }\n"+
            "    b = BankLoad(\"CoopGuestEnd\", EventPlayer());\n"+
            "    BankValueSetFromInt(b, \"End\", \"victories\", BankValueGetAsInt(b, \"End\", \"victories\") + 1);\n"+
            "    BankSave(b);\n"+
            "    return true;\n}\n");
        sb.Append("bool CoopGuestVictory(bool testConds, bool runActions) {\n"+
            "    if (runActions && PlayerStatus("+guest+") == c_playerStatusActive) { GameOver("+guest+", c_gameOverVictory, false, false); }\n"+
            "    return true;\n}\n"+
            "bool CoopGuestDefeat(bool testConds, bool runActions) {\n"+
            "    if (runActions && PlayerStatus("+guest+") == c_playerStatusActive) { GameOver("+guest+", c_gameOverDefeat, false, false); }\n"+
            "    return true;\n}\n");
        sb.Append("void CoopSeparateStart() {\n    trigger pickup = TriggerCreate(\"CoopPickupUsed\");\n");
        sb.Append("    TriggerAddEventPlayerLeft(TriggerCreate(\"CoopGuestVictory\"), 1, c_gameResultVictory);\n"+
            "    TriggerAddEventPlayerLeft(TriggerCreate(\"CoopGuestDefeat\"), 1, c_gameResultDefeat);\n"+
            (Environment.GetEnvironmentVariable("SC2_COOP_TEST_GUESTEND")=="1"?"    TriggerAddEventPlayerLeft(TriggerCreate(\"CoopGuestEndTest\"), "+guest+", c_gameResultVictory);\n":""));
        if(!authored)sb.Append("    CoopAutoStart();\n");
        foreach(var name in pickups.Select(p=>p.Item1).Distinct())sb.Append("    TriggerAddEventUnitAbility(pickup, null, AbilityCommand(\""+name+"\", 0), c_unitAbilStageExecute, false);\n");
        // Campaign tech for the guest in Kit's library (Blizzard's: CoopLoadCampaignData).
        if(kit)sb.Append("    libWoLC_gf_WC_UpdateTechStates("+guest+");\n"+
            "    libWoLC_gf_WC_ApplyTech("+guest+");\n"+(own?"    CoopOwnTech();\n":""));
        sb.Append("}\n");
        code=sb.ToString();
        Program.Log("Separate armies (guest player "+guest+(authored?", the map's own slot":", cloned slot")+"): "+
            (ownCounts?"the map counts the guest's units itself":groups+" unit groups count both armies, "+owners+" owner checks")+", "+
            (ownTech||ownMoney||ownUnits?"the map gives the guest its own "+string.Join(", ",new[]{ownTech?"tech":null,ownMoney?"money":null,ownUnits?"units":null}.Where(x=>x!=null))+" (not mirrored), ":"")+
            mirrored+" money/tech calls mirrored, "+given+" unit gifts ("+SeparateOptions.UnitChoices[units]+"), "+vision+" vision shares, "+caches+" scripted and "+pickups.Select(p=>p.Item1).Distinct().Count()+" data resource pickups; mission money: "+SeparateOptions.MoneyChoices[money]+(own?"; the guest has their own upgrades":""));
        return s;
    }
}
