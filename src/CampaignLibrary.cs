// The campaigns the launcher offers: everything in Custom Campaign Manager's library (StarCraft II\Maps\CustomCampaigns) plus
// the folders the player added. Nothing is copied or written there; campaigns are played from where they are. (CCM moves a
// campaign's mods to StarCraft II\Mods when it loads or imports it; its Set button only copies maps to Maps\Campaign.)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// metadata.txt, read like CCM does: each line is split at its first "=", keys are lower-cased, keys CCM doesn't know are
// ignored (so SC2Coop's own "coop." fields are safe in it). A missing file gives empty fields.
class CampaignMetadata {
    readonly Dictionary<string,string> fields=new Dictionary<string,string>();
    public string Title{get{return Get("title");}}
    public string Author{get{return Get("author");}}
    public string Version{get{return Get("version");}}
    public string Description{get{return Get("desc");}}
    // Optional: an id of the campaign's own, so renaming or moving it keeps its co-op save.
    public string Id{get{return Get("coop.id");}}
    public string Get(string key){string v;return fields.TryGetValue(key,out v)?v:"";}
    public static CampaignMetadata Read(string dir) {
        var m=new CampaignMetadata();
        try {
            string p=Path.Combine(dir,"metadata.txt");if(!File.Exists(p))return m;
            byte[] b=File.ReadAllBytes(p);
            string text;try{text=new UTF8Encoding(false,true).GetString(b);}catch(ArgumentException){text=Encoding.Default.GetString(b);}
            foreach(var line in text.TrimStart('\uFEFF').Split('\n')) {
                int eq=line.IndexOf('=');if(eq>0)m.fields[line.Substring(0,eq).Trim().ToLowerInvariant()]=line.Substring(eq+1).Trim();
            }
        } catch { }
        return m;
    }
    // WoL, HotS, LotV, NCO or "": the same words, in the same order, that CCM looks for.
    public string Kind{get{
        string c=Get("campaign").ToLowerInvariant();
        if(c.Contains("wings")||c.Contains("liberty")||c.Contains("wol"))return "WoL";
        if(c.Contains("heart")||c.Contains("swarm")||c.Contains("hots"))return "HotS";
        if(c.Contains("legacy")||c.Contains("void")||c.Contains("lotv"))return "LotV";
        if(c.Contains("nova")||c.Contains("covert")||c.Contains("ops")||c.Contains("nco"))return "NCO";
        return "";
    }}
}

class CampaignEntry {
    public string Dir,Container,Kind="",Problem;public CampaignMetadata Meta;public int Maps;public List<string> Missing=new List<string>();
    // For campaigns with the same title; and whether there is a co-op save.
    public bool ShowFolder,HasSave;
    public string Title{get{return Meta.Title!=""?Meta.Title:Container;}}
    public bool Playable{get{return Problem==null;}}
    public override string ToString(){return Title+(ShowFolder?"  ["+Container+"]":"");}
    // What the list shows: if this is unchanged, the list is left alone.
    public string Signature{get{return string.Join("\t",Dir,Title,Kind,Meta.Version,Meta.Author,Meta.Description,Problem,string.Join(",",Missing),ShowFolder,HasSave,Maps);}}
}

static class CampaignLibrary {
    // Sub-folders that belong to the campaign above them.
    static readonly HashSet<string> Parts=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"evolution","voidprologue"};
    static readonly Regex Generic=new Regex("^(campaign|maps|swarm|void|nova)$",RegexOptions.IgnoreCase);
    static readonly Regex StoryMap=new Regex(@"^(?:t(?:raynor|hanson|horner|tychus|tosh|zeratul|valerian)|z(?:char|expedition|zerus|hybrid|korhal|space|lab)|p(?:aiur|korhal|moebius|purifier|shakuras|taldarim|ulnar)|nova)\d",RegexOptions.IgnoreCase);
    const int MaxDepth=6,MaxFolders=20000;

    static string AppFile(string name){return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SC2Coop",name);}
    public static string Full(string p){try{string f=Path.GetFullPath(p.Trim());return f.Length<=3?f:f.TrimEnd('\\','/');}catch{return (p??"").Trim();}}
    public static bool Same(string a,string b){return string.Equals(Full(a),Full(b),StringComparison.OrdinalIgnoreCase);}

    // Folders the player added (campaign-folders.txt, one per line).
    public static List<string> Added() {
        try{return File.ReadAllLines(AppFile("campaign-folders.txt")).Select(l=>l.Trim()).Where(l=>l!="").ToList();}catch{return new List<string>();}
    }
    static void SaveAdded(List<string> list){string f=AppFile("campaign-folders.txt");Directory.CreateDirectory(Path.GetDirectoryName(f));File.WriteAllLines(f,list);}
    public static void Add(string dir){var l=Added();if(!l.Any(x=>Same(x,dir)))l.Add(Full(dir));SaveAdded(l);}
    public static void Remove(string dir){SaveAdded(Added().Where(x=>!Same(x,dir)).ToList());}

    // A StarCraft II folder or its Maps folder means CCM's library in it; a part of a campaign means the campaign.
    public static string Normalize(string dir) {
        dir=Full(dir);
        foreach(var lib in new[]{Path.Combine(dir,"Maps","CustomCampaigns"),Path.Combine(dir,"CustomCampaigns")})if(Directory.Exists(lib))return lib;
        string up=Path.GetDirectoryName(dir);
        if(Parts.Contains(Path.GetFileName(dir))&&up!=null&&IsCampaign(up,MapNames(up)))return up;
        return dir;
    }
    // CCM's library: of the StarCraft II the launcher is prepared for, else the one CCM uses, else the one found by itself.
    public static string Ccm(string install) {
        string ccm=null;
        try{ccm=Path.GetDirectoryName(File.ReadLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"SC2CCM","SC2CCM.txt")).First().Trim());}catch{}
        foreach(var sc2 in new[]{install,ccm,LauncherController.GuessInstall()}) {
            if(string.IsNullOrEmpty(sc2))continue;
            string lib=Path.Combine(sc2,"Maps","CustomCampaigns");if(Directory.Exists(lib))return lib;
        }
        return null;
    }

    static List<string> MapNames(string dir) {
        try{return Directory.EnumerateFileSystemEntries(dir,"*.SC2Map").Select(Path.GetFileNameWithoutExtension).ToList();}catch{return new List<string>();}
    }
    static bool Has(List<string> maps,string name){return maps.Contains(name,StringComparer.OrdinalIgnoreCase);}
    // A campaign folder: a hub map, or maps and a metadata.txt, or several of Blizzard's campaign missions. Loose maps aren't.
    static bool IsCampaign(string dir,List<string> maps) {
        if(maps.Count==0)return false;
        return Has(maps,"TStory01")||Has(maps,"ZStoryChar")||maps.Count(m=>StoryMap.IsMatch(m))>=5||File.Exists(Path.Combine(dir,"metadata.txt"));
    }
    // The folder a person would know the campaign by: past "Maps\campaign" and the like.
    public static string Container(string dir) {
        string d=Full(dir);
        while(Generic.IsMatch(Path.GetFileName(d))&&!string.IsNullOrEmpty(Path.GetDirectoryName(d)))d=Path.GetDirectoryName(d);
        string n=Path.GetFileName(d);return n!=""?n:d;
    }

    // Finds the campaigns under the roots. last: the campaign played last, offered wherever it is.
    public static List<CampaignEntry> Scan(string install,IEnumerable<string> roots,string last) {
        var found=new Dictionary<string,CampaignEntry>(StringComparer.OrdinalIgnoreCase);var modDeps=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach(var r in roots){int left=MaxFolders;Walk(install,Full(r),0,ref left,found,modDeps);}
        if(!string.IsNullOrEmpty(last)&&Directory.Exists(last)){string d=Full(last);if(!found.ContainsKey(d))found[d]=Read(install,d,MapNames(d),modDeps);}
        var list=found.Values.ToList();
        foreach(var g in list.GroupBy(e=>e.Title,StringComparer.OrdinalIgnoreCase))if(g.Count()>1)foreach(var e in g)e.ShowFolder=true;
        string[] kinds={"WoL","HotS","LotV","NCO",""};
        return list.OrderBy(e=>!string.IsNullOrEmpty(last)&&Same(e.Dir,last)?0:1).ThenBy(e=>e.Playable?0:1).ThenBy(e=>Array.IndexOf(kinds,e.Kind))
            .ThenBy(e=>e.Title,StringComparer.CurrentCultureIgnoreCase).ThenBy(e=>e.Dir,StringComparer.OrdinalIgnoreCase).ToList();
    }
    static void Walk(string install,string dir,int depth,ref int left,Dictionary<string,CampaignEntry> found,Dictionary<string,byte[]> modDeps) {
        if(left--<=0)return;
        var maps=MapNames(dir);
        if(!found.ContainsKey(dir)&&IsCampaign(dir,maps))found[dir]=Read(install,dir,maps,modDeps);
        if(depth>=MaxDepth)return;
        string[] subs;try{subs=Directory.GetDirectories(dir);}catch{return;}
        foreach(var s in subs) {
            string n=Path.GetFileName(s);
            // Maps and mods saved as component folders, links (they can loop), and parts of this campaign.
            if(n.EndsWith(".SC2Map",StringComparison.OrdinalIgnoreCase)||n.EndsWith(".SC2Mod",StringComparison.OrdinalIgnoreCase)||n.StartsWith("$")||Parts.Contains(n))continue;
            try{if((File.GetAttributes(s)&FileAttributes.ReparsePoint)!=0)continue;}catch{continue;}
            Walk(install,s,depth+1,ref left,found,modDeps);
        }
    }
    static CampaignEntry Read(string install,string dir,List<string> maps,Dictionary<string,byte[]> modDeps) {
        var e=new CampaignEntry{Dir=dir,Container=Container(dir),Meta=CampaignMetadata.Read(dir),Maps=maps.Count};
        bool wol=Has(maps,"TStory01"),hots=Has(maps,"ZStoryChar");
        e.Kind=e.Meta.Kind;
        if(e.Kind=="")e.Kind=wol?"WoL":hots?"HotS":maps.Any(m=>Regex.IsMatch(m,@"^nova\d",RegexOptions.IgnoreCase))?"NCO":
            maps.Where(m=>StoryMap.IsMatch(m)).GroupBy(m=>char.ToLowerInvariant(m[0])).OrderByDescending(g=>g.Count()).Select(g=>g.Key=='t'?"WoL":g.Key=='z'?"HotS":g.Key=='p'?"LotV":"").FirstOrDefault()??"";
        // What CampaignRun needs: the Hyperion, or HotS's planet hubs.
        if(!wol&&!hots)e.Problem=maps.Count==0?"there are no campaign maps in this folder":
            e.Kind=="LotV"?"Legacy of the Void campaigns don't work in co-op yet":e.Kind=="NCO"?"Nova Covert Ops campaigns don't work in co-op yet":
            e.Kind=="HotS"?"it has no hub map (ZStoryChar)":e.Kind=="WoL"?"it has no hub map (TStory01)":"it has no hub map (TStory01 or ZStoryChar)";
        else if(!string.IsNullOrEmpty(install)) {
            var missing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var mapDir in new[]{dir,Path.Combine(dir,"evolution")}) {
                if(!Directory.Exists(mapDir))continue;
                foreach(var p in Directory.GetFileSystemEntries(mapDir,"*.SC2Map"))
                    try{var di=MapArchive.ReadFile(p,"DocumentInfo");if(di!=null)foreach(var m in CampaignMaps.MissingMods(install,di,modDeps))missing.Add(m);}catch{}
            }
            e.Missing=missing.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToList();
        }
        return e;
    }
}
