using System.IO.Ports;
using System.Management;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
namespace GameShark.Transport;

public sealed record AdapterCandidate(string Port,string Identity) {
    // A recorded endpoint is provenance, not a permanent installation credential.
    public static bool WellFormed(AdapterCandidate? candidate)=>candidate is not null&&!string.IsNullOrWhiteSpace(candidate.Port)&&!string.IsNullOrWhiteSpace(candidate.Identity);
    public override string ToString()=>Port+" — "+Identity;
}
public sealed record DeviceInventory(string[] Ports,AdapterCandidate[] Candidates,string Note) {
    public AdapterCandidate? Automatic => Candidates.Length==1?Candidates[0]:null;
}
public static class DeviceDiscovery {
    public static bool MatchesUsbId(string id)=>Regex.IsMatch(id,@"(?:^|[\\&])VID_1209&PID_B011(?:$|[\\&])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    public static DeviceInventory Scan(){
        var ports=SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x).ToArray();
        try{
            AdapterCandidate[] matches=OperatingSystem.IsWindows()?Windows(ports):OperatingSystem.IsLinux()?Linux(ports):[];
            return new(ports,matches,OperatingSystem.IsMacOS()?"macOS USB identity discovery is not implemented yet; no serial ports will be opened.":"USB candidates only; firmware not verified. Discovery does not open ports.");
        }catch(Exception e){return new(ports,[],"USB identification failed: "+e.Message+". No port will be opened.");}
    }
    [SupportedOSPlatform("windows")]
    static AdapterCandidate[] Windows(string[] ports){
        var result=new List<AdapterCandidate>();
        using var search=new ManagementObjectSearcher("SELECT Name,PNPDeviceID,HardwareID,Present FROM Win32_PnPEntity WHERE Present = TRUE");
        search.Options.Timeout=TimeSpan.FromSeconds(8);
        using var rows=search.Get();
        foreach(ManagementObject row in rows){using(row){
            string name=row["Name"] as string??"",id=row["PNPDeviceID"] as string??"";
            var hw=row["HardwareID"] as string[]??[];
            if(!MatchesUsbId(id)&&!hw.Any(MatchesUsbId))continue;
            var m=Regex.Match(name,@"\((COM[1-9][0-9]*)\)\s*$",RegexOptions.IgnoreCase);
            if(!m.Success)continue;
            var port=ports.FirstOrDefault(p=>p.Equals(m.Groups[1].Value,StringComparison.OrdinalIgnoreCase));
            if(port!=null&&!string.IsNullOrEmpty(id))result.Add(new(port,id));
        }}
        return Unique(result);
    }
    static AdapterCandidate[] Linux(string[] ports){
        var result=new List<AdapterCandidate>();
        foreach(var port in ports){
            // Resolve the tty's own /sys/class/tty symlink, not its "device" child symlink:
            // the device symlink's relative target mis-resolves through the class-symlink parent.
            var node=new DirectoryInfo(Path.Combine("/sys/class/tty",Path.GetFileName(port)));
            if(!node.Exists)continue;
            var dir=node.ResolveLinkTarget(true) as DirectoryInfo;if(dir==null)continue;
            for(int depth=0;dir!=null&&depth<12;depth++,dir=dir.Parent){
                var vid=Path.Combine(dir.FullName,"idVendor");var pid=Path.Combine(dir.FullName,"idProduct");
                if(!File.Exists(vid)||!File.Exists(pid))continue;
                if(File.ReadAllText(vid).Trim().Equals("1209",StringComparison.OrdinalIgnoreCase)&&File.ReadAllText(pid).Trim().Equals("b011",StringComparison.OrdinalIgnoreCase))result.Add(new(port,dir.FullName));
                break;
            }
        }
        return Unique(result);
    }
    public static AdapterCandidate[] Unique(IEnumerable<AdapterCandidate> candidates)=>candidates.GroupBy(c=>c.Port,StringComparer.OrdinalIgnoreCase).Where(g=>g.Select(c=>c.Identity).Distinct(StringComparer.OrdinalIgnoreCase).Count()==1).Select(g=>g.First()).OrderBy(c=>c.Port).ToArray();
    public static void RequirePresent(AdapterCandidate chosen,DeviceInventory fresh){if(!fresh.Candidates.Any(c=>c.Port.Equals(chosen.Port,StringComparison.OrdinalIgnoreCase)&&c.Identity.Equals(chosen.Identity,StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("Adapter is missing or its identity changed. Detect again; no port opened.");}
}
