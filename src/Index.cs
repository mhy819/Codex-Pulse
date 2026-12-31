using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;

namespace Pulse {
    internal static class Locations {
        public static readonly string Home = Path.GetFullPath(Environment.GetEnvironmentVariable("CODEX_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"));
        public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexPulse");
        public static string Key(string s) {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-","").Substring(0,32);
        }
    }

    // Store only counters, dates, IDs and short labels. No conversation text, titles or credentials.
    internal sealed class LocalCache {
        readonly string directory;
        static readonly int processId=GetId();
        static int GetId() {using(var process=Process.GetCurrentProcess()) return process.Id;}
        int invalid,failures;
        public int Invalid {get{return invalid;}}
        public int Failures {get{return failures;}}
        public int Prune(IEnumerable<string> files) {
            if(directory==null || !Directory.Exists(directory)) return 0;
            int removed=0;
            try {
                for(var d=new DirectoryInfo(directory);d!=null;d=d.Parent)
                    if((d.Attributes&FileAttributes.ReparsePoint)!=0) return 0;
                var keep=new HashSet<string>(files.Select(Name),StringComparer.OrdinalIgnoreCase);
                foreach(var entry in new DirectoryInfo(directory).GetFiles("*.bin")) {
                    if(keep.Contains(entry.FullName) || entry.Name.Length!=36 ||
                       (entry.Attributes&FileAttributes.ReparsePoint)!=0) continue;
                    string key=Path.GetFileNameWithoutExtension(entry.Name);
                    if(key.Any(c=>!Uri.IsHexDigit(c))) continue;
                    try {
                        using(var reader=new BinaryReader(File.OpenRead(entry.FullName)))
                            if(!IndexStore.Owned(reader,key)) continue;
                        entry.Delete();removed++;
                    } catch(IOException) {} catch(UnauthorizedAccessException) {}
                }
            } catch(IOException) {} catch(UnauthorizedAccessException) {}
            return removed;
        }
        public LocalCache(string dir) { directory=dir==null?null:Path.GetFullPath(dir); }
        string Name(string file) {
            return Path.Combine(directory,Locations.Key(file.ToUpperInvariant())+".bin");
        }
        public FileState Restore(FileInfo info) {
            if (directory == null) return null;
            string name=Name(info.FullName);
            if (!File.Exists(name)) return null;
            try {
                using (var stream=File.OpenRead(name))
                {
                    var f=IndexStore.Read(stream,Path.GetFileNameWithoutExtension(name));
                    f.ShareMetadata(0,0);
                    if (f.Schema!=FileState.Format || f.Events == null || f.Offset < 0 || f.Offset > f.Size || f.Size > info.Length ||
                        f.Modified > info.LastWriteTimeUtc.Ticks ||
                        (f.Size == info.Length && f.Modified != info.LastWriteTimeUtc.Ticks)) return null;
                    return f;
                }
            } catch (Exception) { Interlocked.Increment(ref invalid);return null; } // Retry source.
        }
        public void Save(string file,FileState state) {
            if (directory == null) return;
            string name=Name(file);
            string tmp=name+"."+processId+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                Directory.CreateDirectory(directory);
                using (var stream = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    IndexStore.Write(stream,Path.GetFileNameWithoutExtension(name),state);
                if (File.Exists(name)) File.Replace(tmp,name,null);
                else File.Move(tmp,name);
            } catch (Exception) {
                Interlocked.Increment(ref failures);
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) {} catch (UnauthorizedAccessException) {}
            }
        }
    }

    internal sealed class UsageIndex {
        readonly string home;
        readonly Func<long> clock;
        readonly LocalCache cache;
        readonly Dictionary<string, FileState> files = new Dictionary<string,FileState>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,long> savedAt = new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,string> titles = new Dictionary<string,string>();
        readonly byte[] buffer=new byte[262144];
        long titleStamp=-1, lastHour=-1;
        int previousErrors=-1, previousTarget=-1;
        public Snapshot Current;
        public int DiskReads { get; private set; }
        public int WarmReads { get; private set; }
        // Hash paths so an independent audit can read exactly the same complete
        // prefix of each growing rollout, without exporting any absolute paths.
        public Dictionary<string,long> ReadOffsets() {
            return files.ToDictionary(kv=>Locations.Key(kv.Key.ToUpperInvariant()),kv=>kv.Value.Offset);
        }
        public UsageIndex(string root,string cacheDir,Func<long> time=null) {
            home=root;
            clock=time??(()=>Clock.Now);
            cache=new LocalCache(cacheDir == null ? null : Path.Combine(cacheDir,"index-v"+FileState.Format,Locations.Key(root)));
        }
        bool LoadTitles() {
            var fi = new FileInfo(Path.Combine(home,"session_index.jsonl"));
            long stamp=fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0;
            if (titleStamp==stamp) return false;
            titles.Clear();
            if (fi.Exists) {
                using (var stream=File.Open(fi.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                using (var reader=new StreamReader(stream,Encoding.UTF8)) {
                    string line;
                    while ((line=reader.ReadLine()) != null) {
                        try {
                            var obj=Json.Parse(line);
                            string id=obj.Str("id"), name=obj.Str("thread_name");
                            if (!string.IsNullOrEmpty(id) && !string.IsNullOrWhiteSpace(name))
                                titles[id]=name.Replace('\n',' ').Replace('\r',' ').Trim();
                        } catch (ArgumentException) {} catch (InvalidOperationException) {}
                    }
                }
            }
            titleStamp=stamp;
            return true;
        }
        static void Collect(DirectoryInfo dir,List<FileInfo> list,ref int errors) {
            if (!dir.Exists) return;
            try {
                foreach (var fi in dir.GetFiles("*.jsonl*")) {
                    if (fi.Name.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase) ||
                        fi.Name.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase)) list.Add(fi);
                }
                foreach (var sub in dir.GetDirectories()) {
                    if ((sub.Attributes & FileAttributes.ReparsePoint)==0) Collect(sub,list,ref errors);
                }
            } catch (IOException) { errors++; } catch (UnauthorizedAccessException) { errors++; }
        }


        readonly HashSet<string> knownKeys=new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> shared=new HashSet<string>(StringComparer.Ordinal);
        bool canAppend;
        int previousBad;
        long lastPrune;
        public int Pruned {get;private set;}
        public int Invalid {get{return cache.Invalid;}}
        public int WriteErrors {get{return cache.Failures;}}
        public int Workers=3;
        public bool Maintain=true;
        public long LastMs {get;private set;}
        public long StartupMs {get;private set;}
        public long LastIncrementMs {get;private set;}
        public long LastIncrementAt {get;private set;}
        public int LastRead {get;private set;}
        public int Changes {get;private set;}
        public int Incomplete {get;private set;}
        public int Incremental {get;private set;}
        public UsageIndex Rebuild(string folder) {
            return new UsageIndex(home,folder,clock){Workers=Workers,Maintain=Maintain,ignoreCache=true};
        }
        bool ignoreCache;
        sealed class Entry {
            public FileState State;
            public bool Cached,Read,Saved;
            public string Path,Error;
            public long Tick;
        }
        Entry Fetch(FileInfo fi,byte[] block,bool notified=false) {
            string path=fi.FullName;
            var entry=new Entry{Path=path};
            try {
                FileState f;
                bool known=files.TryGetValue(path,out f);
                if(!known && !ignoreCache) {
                    f=cache.Restore(fi);
                    entry.Cached=f!=null;
                }
                var prior=f;
                // A restored cache, or a writer's explicit notification, must
                // be verified even when length and modification time match.
                if(!known || notified || f.Size!=fi.Length || f.Modified!=fi.LastWriteTimeUtc.Ticks ||
                   f.Created!=fi.CreationTimeUtc.Ticks) {
                    f=Rollout.Read(fi,f,block,out entry.Read);
                    if(f!=prior) entry.Cached=false;
                }
                f.Archived=path.StartsWith(Path.Combine(home,"archived_sessions")+Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
                long saved;
                if (entry.Read && (f!=prior || !savedAt.TryGetValue(path,out saved) || Clock.Now-saved>=30)) {
                    cache.Save(path,f);
                    entry.Saved=true;entry.Tick=Clock.Now;
                }
                entry.State=f;
            } catch(Exception e) {
                if(e is OutOfMemoryException) throw;
                entry.Error=(e is DllNotFoundException || e is BadImageFormatException)?
                    "请检查 libzstd.dll，部分压缩记录不可用" : "部分记录读取失败 · "+e.GetType().Name;
            }
            return entry;
        }
        void Accept(Entry e) {
            if(e.Cached) WarmReads++;
            if(e.Read) DiskReads++;
            if(e.Saved) savedAt[e.Path]=e.Tick;
            files[e.Path]=e.State;
        }
        void PrepareKeys() {
            knownKeys.Clear();
            shared.Clear();
            foreach(var group in files.Values.GroupBy(f=>f.Id)) if(group.Count()>1) shared.Add(group.Key);
            canAppend=Current.Duplicates==0 && Current.Unreadable==0;
            if(canAppend) foreach(var t in Current.Threads.Values)
                foreach(var s in t.Samples) knownKeys.Add(s.Key);
            previousBad=Current.BadLines;
        }
        public Snapshot Scan(Action<Snapshot> progress=null) {
            return Run(null,progress);
        }
        // Paths are hints from the watcher only. Never open an unknown path:
        // re-enumerate for creation, rename, truncation or archive replacement.
        public Snapshot Changed(IEnumerable<string> paths) {return Run(paths,null);}
        Snapshot Run(IEnumerable<string> hints,Action<Snapshot> progress) {
            var sw=Stopwatch.StartNew();
            int reads=DiskReads,increments=Incremental;
            var prior=Current;
            long now=clock();
            if(hints==null || !Append(hints,now)) {
                Full(now,progress);
                // Rollouts may move to the archive, or switch to zstd between
                // listing and opening. Re-enumerate once, reusing valid data.
                if(Current.Unreadable>0) Full(clock(),null);
            }
            LastRead=DiskReads-reads;
            if(prior!=Current) Incomplete=files.Values.Count(f=>f.Offset<f.Size);
            LastMs=sw.ElapsedMilliseconds;
            if(prior==null) StartupMs=LastMs;
            if(Current!=prior && prior!=null) Changes++;
            if(Incremental!=increments) {
                LastIncrementMs=LastMs;LastIncrementAt=clock();
            }
            return Current;
        }
        bool Append(IEnumerable<string> hints,long now) {
            if(!canAppend || Current==null || now/3600!=lastHour || Current.BadLines>0) return false;
            var touched=new List<FileInfo>();
            foreach(var path in hints.Distinct(StringComparer.OrdinalIgnoreCase)) {
                FileState f;
                if(!files.TryGetValue(path,out f) || string.IsNullOrEmpty(f.Id) || shared.Contains(f.Id) ||
                   !path.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)) return false;
                var fi=new FileInfo(path);
                if(!fi.Exists || fi.Length<f.Size || fi.LastWriteTimeUtc.Ticks<f.Modified) return false;
                touched.Add(fi);
            }
            if(touched.Count==0) return true;
            bool simple=true,newQuota=false;
            var updated=new List<FileState>();
            foreach(var fi in touched) {
                var f=files[fi.FullName];
                string id=f.Id;
                int count=f.Events.Count,quotaCount=f.Quotas.Count;
                var tail=count==0?null:f.Events[count-1];
                Entry e=Fetch(fi,buffer,true);
                if(e.Error!=null) {
                    files.Remove(e.Path);savedAt.Remove(e.Path);simple=false;break;
                }
                if(!e.Read) continue;
                Accept(e);
                if(f.Quotas.Count!=quotaCount) newQuota=true;
                if(e.State!=f || f.Id!=id || f.BadLines!=0 || f.Events.Count<count ||
                    (count>0 && f.Events[count-1]!=tail)) simple=false;
                for(int i=count;i<f.Events.Count;i++) if(!knownKeys.Add(f.Events[i].Key)) simple=false;
                updated.Add(f);
            }
            if(!simple) {
                // Force a canonical merge even if the changed bytes have already
                // been consumed. Preserve deterministic duplicate ownership.
                previousTarget=-1;
                return false;
            }
            if(updated.Count==0) return true;
            var snap=new Snapshot{Files=Current.Files,Target=Current.Target,BadLines=previousBad,
                Threads=new Dictionary<string,ThreadStats>(Current.Threads),Quotas=newQuota?new List<Quota>(Current.Quotas.Count+8):Current.Quotas,
                LocalQuota=newQuota?null:Current.LocalQuota};
            foreach(var f in updated) {
                var t=Current.Threads[f.Id];
                snap.Threads[f.Id]=Snapshot.RefreshThread(f,t,titles,now);
            }
            if(newQuota) foreach(var f in files.Values) {
                snap.LocalQuota=Quota.Newer(snap.LocalQuota,f.Quota);
                snap.Quotas.AddRange(f.Quotas);
            }
            snap.Totals(now);
            Current=snap;Incremental++;
            return true;
        }
        void Full(long now,Action<Snapshot> progress) {
            int errors=0;
            string warning=null;
            bool changed=false;
            var list=new List<FileInfo>();
            foreach(string d in new[]{"sessions","archived_sessions"})
                Collect(new DirectoryInfo(Path.Combine(home,d)),list,ref errors);
            try {changed=LoadTitles();} catch(IOException){errors++;} catch(UnauthorizedAccessException){errors++;}
            var paths=new HashSet<string>(list.Select(x=>x.FullName),StringComparer.OrdinalIgnoreCase);
            foreach(string path in files.Keys.Where(x=>!paths.Contains(x)).ToArray()) {
                files.Remove(path);savedAt.Remove(path);changed=true;
            }
            var ordered=list.OrderByDescending(x=>x.LastWriteTimeUtc).ToArray();
            var timer=Stopwatch.StartNew();
            bool initial=Current==null && files.Count==0 && ordered.Length>=12 && Workers>1 && Environment.ProcessorCount>1;
            using(var local=new ThreadLocal<byte[]>(()=>new byte[262144])) {
                // Collect worker results separately. Neither dictionary used by
                // the workers is changed until the entire parallel read joins.
                Entry[] batch=initial?new Entry[ordered.Length]:null;
                if(initial) {
                    int done=0;
                    var gate=new object();
                    Parallel.For(0,ordered.Length,new ParallelOptions{MaxDegreeOfParallelism=Math.Min(Workers,Environment.ProcessorCount)},i=>{
                        var e=Fetch(ordered[i],local.Value);
                        lock(gate) {
                            batch[i]=e;done++;
                            if(progress!=null && done<ordered.Length && timer.ElapsedMilliseconds>=900) {
                                var partial=Snapshot.Build(batch.Where(x=>x!=null && x.State!=null).Select(x=>x.State),titles,clock());
                                partial.Target=ordered.Length;partial.Scanning=true;progress(partial);timer.Restart();
                            }
                        }
                    });
                }
                for(int i=0;i<ordered.Length;i++) {
                    var e=initial?batch[i]:Fetch(ordered[i],buffer);
                    if(e.Error!=null) {errors++;warning=e.Error;continue;}
                    if(e.Read || e.Cached) {Accept(e);changed=true;}
                    if(!initial && progress!=null && timer.ElapsedMilliseconds>=900) {
                        var partial=Snapshot.Build(files.Values,titles,clock());
                        partial.Target=list.Count;partial.Scanning=true;progress(partial);timer.Restart();
                    }
                }
            }
            ignoreCache=false;
            long hour=now/3600;
            if(changed || Current==null || previousErrors!=errors || previousTarget!=list.Count || lastHour!=hour) {
                Current=Snapshot.Build(files.Values,titles,clock());
                Current.Target=list.Count;Current.Unreadable=errors;Current.Warning=warning;
                previousErrors=errors;previousTarget=list.Count;lastHour=hour;
                PrepareKeys();
            }
            if(Maintain && errors==0 && paths.Count>0 && (lastPrune==0 || now-lastPrune>=3600)) {
                Pruned+=cache.Prune(paths);lastPrune=now;
            }
        }
    }
}
