// "Hyperion upgrades: Separate" (SeparateOptions.Upgrades): each player keeps their own credits, armory, research and
// mercenaries; mission progress stays the host's. Banks: the guest's launcher puts the guest's own purchases into every
// campaign state the host sends (Merge) and keeps them in a save per campaign and host (CampaignSaves.GuestDir). Missions:
// the guest's slot gets the tech from the guest's own campaign bank (the Galaxy code below, used by SeparateArmies.Apply).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

static class SeparateUpgrades {
    // The banks that hold purchases (Blizzard's library, WoL@Kit) and the sections with them. Mission snapshot banks have
    // sections of the same names, but those are the host's, for restarts.
    public static readonly string[] Banks={"TCampaign","WCampaign"};
    static readonly string[] BlizzardSections={"TechStatus","MercStatus","LabResearchState","LabResearchPointsConverted"};
    static readonly string[] KitSections={"WCampaign|ArmyUpgrade","WCampaign|ArmyUnit","WCampaign|ArmyCategory","WCampaign|Perks","WCampaign|Mercenary"};
    // StoryStage keys: the last map and mission, which the hub pays the reward for when it opens, and the credits.
    static readonly string[] RewardKeys={"2","3","4","5","6"};const string CreditsKey="8",Purchased="2";
    static readonly string[] ProgressSections={"MissionCompletedAge","MissionCompletion"};

    static XDocument Parse(byte[] b){using(var s=new MemoryStream(b))return XDocument.Load(s);}
    public static bool Readable(byte[] b){try{Parse(b);return true;}catch{return false;}}
    static XElement Section(XDocument d,string name){return d==null?null:d.Root.Elements("Section").FirstOrDefault(e=>(string)e.Attribute("name")==name);}
    static XElement Key(XElement section,string name){return section==null?null:section.Elements("Key").FirstOrDefault(e=>(string)e.Attribute("name")==name);}
    static Dictionary<string,XElement> Keys(XElement section) {
        var d=new Dictionary<string,XElement>();if(section!=null)foreach(var k in section.Elements("Key"))d[(string)k.Attribute("name")]=k;
        return d;
    }
    // A key's value, e.g. "int=2"; "" when there is no such key.
    static string Value(XElement key){var v=key==null?null:key.Element("Value");return v==null?"":string.Join(";",v.Attributes().Select(a=>a.Name+"="+a.Value));}
    static int Int(XElement key){var v=key==null?null:key.Element("Value");int n;return v!=null&&int.TryParse((string)v.Attribute("int"),out n)?n:0;}
    static void SetKey(XDocument d,string section,string name,XElement key) {
        var s=Section(d,section);if(s==null)d.Root.Add(s=new XElement("Section",new XAttribute("name",section)));
        var old=Key(s,name);if(old!=null)old.Remove();if(key!=null)s.Add(new XElement(key));
    }
    // Section order and key order differ between two saves of the same state.
    static string Content(XElement section){return string.Join("|",Keys(section).OrderBy(k=>k.Key,StringComparer.Ordinal).Select(k=>k.Key+":"+Value(k.Value)));}

    // The guest's campaign bank: the host's, with the guest's own purchases. before: the host's bank as the mission started
    // (after a mission; else null): what the mission itself changed in those sections, and any credits it gave, reaches the
    // guest too. Mission rewards are no part of it: each hub pays them into its own player's credits when it opens.
    public static byte[] Merge(byte[] host,byte[] own,byte[] before) {
        XDocument r=Parse(host),o=Parse(own),b=before==null?null:Parse(before);
        bool blizzard=Section(r,"StoryStage")!=null||Section(o,"StoryStage")!=null;
        foreach(var name in blizzard?BlizzardSections:KitSections) {
            XElement hostNow=Section(r,name),mine=Section(o,name);
            Dictionary<string,XElement> now=Keys(hostNow),then=Keys(Section(b,name)),result=Keys(mine);
            if(b!=null)foreach(var key in now.Keys.Union(then.Keys)) {
                XElement n,t,m;now.TryGetValue(key,out n);then.TryGetValue(key,out t);result.TryGetValue(key,out m);
                if(Value(n)==Value(t))continue;
                // Changed by the mission: for the guest too, unless the guest's own differs (a purchase). A gift counts anyway.
                bool gift=blizzard&&name!="LabResearchPointsConverted"&&Value(n)=="int="+Purchased;
                if(Value(m)!=Value(t)&&!gift)continue;
                if(n==null)result.Remove(key);else result[key]=n;
            }
            var section=new XElement("Section",new XAttribute("name",name),result.OrderBy(k=>k.Key,StringComparer.Ordinal).Select(k=>new XElement(k.Value)));
            if(hostNow!=null)hostNow.ReplaceWith(section);else r.Root.Add(section);
        }
        if(blizzard) {
            int credits=Int(Key(Section(o,"StoryStage"),CreditsKey));
            if(b!=null)credits+=Math.Max(0,Int(Key(Section(r,"StoryStage"),CreditsKey))-Int(Key(Section(b,"StoryStage"),CreditsKey)));
            SetKey(r,"StoryStage",CreditsKey,new XElement("Key",new XAttribute("name",CreditsKey),new XElement("Value",new XAttribute("int",credits))));
            // At a session's start with the same missions done as when the guest last played: whether the last mission's reward
            // was paid is the guest's own (one hub may have closed before it paid, the other after).
            if(b==null&&ProgressSections.All(n=>Content(Section(r,n))==Content(Section(o,n))))
                foreach(var k in RewardKeys)SetKey(r,"StoryStage",k,Key(Section(o,"StoryStage"),k));
        }
        using(var m=new MemoryStream()) {
            using(var w=System.Xml.XmlWriter.Create(m,new System.Xml.XmlWriterSettings{Encoding=new UTF8Encoding(false),Indent=true,IndentChars="    "}))r.Save(w);
            return m.ToArray();
        }
    }

    // --- missions -------------------------------------------------------------------------------------------------
    // Marks what differs between player 1's and the guest's own purchases (upgrades and abilities), so CoopTechTick, which
    // copies whatever else a mission or mod gave player 1, leaves those alone: CoopOwnScan(false) with the host's tech applied
    // to the guest's slot, CoopOwnScan(true) with the guest's own.
    const string Marks=@"string CoopOwnAbil(string id, int j) { return ""coopOwn|a"" + id + "","" + IntToString(j); }
// A unit whose unlock is each player's own: allowing a unit allows the commands that make it, which CoopTechTick copies.
void CoopOwnUnit(string type) {
    int i = 0;
    abilcmd c;
    while (i <= TechTreeUnitProducedAbilCmdCount(type)) {
        c = TechTreeUnitProducedAbilCmd(type, i);
        i += 1;
        if (c != null) { DataTableSetBool(true, CoopOwnAbil(AbilityCommandGetAbility(c), AbilityCommandGetCommand(c)), true); }
    }
}
bool CoopOwn(string key) { return DataTableGetBool(true, key); }
void CoopOwnScan(bool diff) {
    int i = 1;
    int j;
    int n = CatalogEntryCount(c_gameCatalogUpgrade);
    int c;
    string id;
    int v;
    bool a;
    while (i <= n) {
        id = CatalogEntryGet(c_gameCatalogUpgrade, i);
        i += 1;
        v = TechTreeUpgradeCount($G, id, c_techCountCompleteOnly);
        if (diff) {
            if (v != DataTableGetInt(true, ""coopHost|u"" + id)) { DataTableSetBool(true, ""coopOwn|u"" + id, true); }
        } else {
            if (v != 0) { DataTableSetInt(true, ""coopHost|u"" + id, v); }
        }
    }
    i = 1;
    n = CatalogEntryCount(c_gameCatalogAbil);
    while (i <= n) {
        id = CatalogEntryGet(c_gameCatalogAbil, i);
        i += 1;
        c = CatalogEntryClass(c_gameCatalogAbil, id);
        if (c != c_classIdCAbilTrain && c != c_classIdCAbilBuild && c != c_classIdCAbilResearch) { continue; }
        j = 0;
        while (j < 30) {
            a = TechTreeAbilityIsAllowed($G, AbilityCommand(id, j));
            if (diff) {
                if (a == DataTableGetBool(true, ""coopHost|d"" + id + "","" + IntToString(j))) { DataTableSetBool(true, CoopOwnAbil(id, j), true); }
            } else {
                if (!a) { DataTableSetBool(true, ""coopHost|d"" + id + "","" + IntToString(j), true); }
            }
            j += 1;
        }
    }
}
";
    // Blizzard's library: ApplyCampaignTech works on three global arrays, so the guest's are swapped in from the guest's
    // TCampaign bank and player 1's put back. TRaynor01-03 reset player 1's purchases (the library's debug tech), so the guest
    // gets the same there.
    const string Blizzard=@"int[101] coopOwnTech;
int[17] coopOwnMerc;
int[31] coopOwnResearch;
void CoopOwnApply() {
    bank b;
    int i;
    int x;
    if (libCamp_gv_tS_CurrentMap == libCamp_ge_MapID_MapTRaynor01 || libCamp_gv_tS_CurrentMap == libCamp_ge_MapID_MapTRaynor02 || libCamp_gv_tS_CurrentMap == libCamp_ge_MapID_MapTRaynor03) {
        libCamp_gf_ApplyCampaignTech($G);
        return;
    }
    b = BankLoad(""TCampaign"", $G);
    if (!BankSectionExists(b, ""TechStatus"")) {
        libCamp_gf_ApplyCampaignTech($G);
        return;
    }
    i = 0;
    while (i <= 100) { coopOwnTech[i] = libCamp_gv_tSX_Tech_Status[i]; i += 1; }
    i = 0;
    while (i <= 16) { coopOwnMerc[i] = libCamp_gv_tSX_MercStatus[i]; i += 1; }
    i = 0;
    while (i <= 30) { coopOwnResearch[i] = libCamp_gv_tSX_ResearchState[i]; i += 1; }
    i = libCamp_gv_TSC_TECH_FIRST;
    while (i <= libCamp_gv_TSC_TECH_LAST) {
        libCamp_gv_tSX_Tech_Status[i] = libCamp_gf_TS_LoadTransitionVarInteger(b, ""TechStatus"", IntToString(i), libCamp_ge_StoryTechStates_TechUnavailable);
        i += 1;
    }
    i = libCamp_gv_TSC_MERC_FIRST;
    while (i <= libCamp_gv_TSC_MERC_LAST) {
        x = libCamp_gv_tS_MercID[i];
        libCamp_gv_tSX_MercStatus[x] = libCamp_gf_TS_LoadTransitionVarInteger(b, ""MercStatus"", IntToString(x), 0);
        i += 1;
    }
    i = libCamp_gv_TSC_RESEARCH_FIRST;
    while (i <= libCamp_gv_TSC_RESEARCH_LAST) {
        x = libCamp_gv_tS_ResearchID[i];
        libCamp_gv_tSX_ResearchState[x] = libCamp_gf_TS_LoadTransitionVarInteger(b, ""LabResearchState"", IntToString(x), libCamp_ge_StoryResearchState_ResearchStateAvailable);
        i += 1;
    }
    libCamp_gf_ApplyCampaignTech($G);
$M    i = 0;
    while (i <= 100) { libCamp_gv_tSX_Tech_Status[i] = coopOwnTech[i]; i += 1; }
    i = 0;
    while (i <= 16) { libCamp_gv_tSX_MercStatus[i] = coopOwnMerc[i]; i += 1; }
    i = 0;
    while (i <= 30) { libCamp_gv_tSX_ResearchState[i] = coopOwnResearch[i]; i += 1; }
}
void CoopOwnTech() {
    libCamp_gf_ApplyCampaignTech($G);
    CoopOwnScan(false);
    CoopOwnApply();
    CoopOwnScan(true);
}
";
    // WoL@Kit: its perk and mercenary functions are player 1 only, so those parts are done here for the guest. Player 1's
    // purchases wait in a bank that is never saved.
    const string Kit=@"void CoopOwnKitApply() {
    int i;
    string id;
    libWoLC_gf_WC_ApplyArmyTech($G);
    i = 1;
    while (i <= UserDataInstanceCount(""CampaignPerk"")) {
        libWoLC_gf_EnableDisableLabResearchForPlayer(false, UserDataInstance(""CampaignPerk"", i), $G);
        i += 1;
    }
    i = 1;
    while (i <= UserDataInstanceCount(""CampaignPerk"")) {
        id = UserDataInstance(""CampaignPerk"", i);
        i += 1;
        if (libWoLC_gf_WC_PerkStateCheck(id, libWoLC_ge_WC_PerkState_Active)) { libWoLC_gf_EnableDisableLabResearchForPlayer(true, id, $G); }
    }
    i = 1;
    while (i <= UserDataInstanceCount(""Mercenaries"")) {
        id = UserDataInstance(""Mercenaries"", i);
        i += 1;
        if (libWoLC_gf_WC_MercenaryArmyCategory(id) != null) {
            libWoLC_gf_EnableCampaignTechUnit(libWoLC_gf_WC_MercenaryPurchased(id), libWoLC_gf_WC_TechUnitOfArmyCategory(libWoLC_gf_WC_MercenaryArmyCategory(id)), $G);
        }
    }
}
void CoopOwnKitLoad(bank b) {
    libWoLC_gf_WC_LoadArmyCategoryFromBank(b, ""WCampaign|ArmyCategory"");
    libWoLC_gf_WC_LoadArmyUnitsFromBank(b, ""WCampaign|ArmyUnit"");
    libWoLC_gf_WC_LoadArmyUpgradesFromBank(b, ""WCampaign|ArmyUpgrade"");
    libWoLC_gf_WC_LoadPerksFromBank(b, ""WCampaign|Perks"");
    libWoLC_gf_WC_LoadMercenaryFromBank(b, ""WCampaign|Mercenary"");
}
void CoopOwnTech() {
    bank b;
    bank s;
    CoopOwnKitApply();
    CoopOwnScan(false);
    b = BankLoad(""WCampaign"", $G);
    if (!BankSectionExists(b, ""WCampaign|Perks"")) { return; }
    s = BankLoad(""CoopOwnState"", 1);
    libWoLC_gf_WC_SaveArmyCategoryToBank(s, ""WCampaign|ArmyCategory"");
    libWoLC_gf_WC_SaveArmyUnitsToBank(s, ""WCampaign|ArmyUnit"");
    libWoLC_gf_WC_SaveArmyUpgradesToBank(s, ""WCampaign|ArmyUpgrade"");
    libWoLC_gf_WC_SavePerksToBank(s, ""WCampaign|Perks"");
    libWoLC_gf_WC_SaveMercenaryToBank(s, ""WCampaign|Mercenary"");
    CoopOwnKitLoad(b);
    libWoLC_gf_WC_UpdateTechStates($G);
    CoopOwnKitApply();
    CoopOwnKitLoad(s);
    libWoLC_gf_WC_UpdateTechStates(1);
    CoopOwnScan(true);
}
";
    // Unlocks a mod's own library ties to player 1's research or armory (WoL+: Zeus with the Hercules research, tech labs without
    // the tech reactor), read from its script and decided from the guest's own purchases instead. Runs while those are swapped in.
    public static string ModUnlocks(string install,SortedDictionary<string,byte[]> map) {
        var sb=new StringBuilder();byte[] b;
        try {
            foreach(var mod in TeamColors.ModPaths(install,map.TryGetValue("DocumentInfo",out b)?b:null)) {
                // Scripts of a folder mod only: a packed one has no listing to go by.
                string dir=Path.Combine(mod,"Base.SC2Data");if(!Directory.Exists(dir))continue;
                foreach(var p in Directory.GetFiles(dir,"Lib*.galaxy"))sb.Append(Unlocks(File.ReadAllText(p)));
            }
        } catch(Exception e){Program.Log("Could not read the mods' unlocks: "+e.Message);}
        return sb.ToString();
    }
    static string Unlocks(string script) {
        var sb=new StringBuilder();
        foreach(Match m in Regex.Matches(script,@"if \(\((libCamp_gf_Story(?:Research|Tech)StateCheck\(\w+, \w+\) == (?:true|false))\)\) \{((?:\s*TechTreeUnitAllow\(1, ""\w+"", (?:true|false)\);)+)\s*\}")) {
            var calls=Regex.Matches(m.Groups[2].Value,@"TechTreeUnitAllow\(1, (""\w+""), (true|false)\)").Cast<Match>().ToList();
            foreach(var c in calls)sb.Append("    CoopOwnUnit("+c.Groups[1].Value+");\n");
            sb.Append("    if ("+m.Groups[1].Value+") {\n"+string.Concat(calls.Select(c=>"        TechTreeUnitAllow($G, "+c.Groups[1].Value+", "+c.Groups[2].Value+");\n"))+"    }\n");
        }
        return sb.ToString();
    }
    // CoopOwnTech() and what it needs.
    public static string Code(bool kit,string guest,string modUnlocks){return (Marks+(kit?Kit:Blizzard)).Replace("\r\n","\n").Replace("$M",modUnlocks).Replace("$G",guest);}
}
