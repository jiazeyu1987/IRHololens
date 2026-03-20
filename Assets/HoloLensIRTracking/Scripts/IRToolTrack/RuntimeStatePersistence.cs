using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

internal sealed class RuntimeStatePersistence
{
    private readonly string persistentRootPath;
    private readonly string runtimeStateFileName;
    private readonly string runtimeStateModelsDirName;

    public RuntimeStatePersistence(string persistentRootPath, string runtimeStateFileName, string runtimeStateModelsDirName)
    {
        this.persistentRootPath = string.IsNullOrWhiteSpace(persistentRootPath)
            ? Application.persistentDataPath
            : persistentRootPath;
        this.runtimeStateFileName = runtimeStateFileName ?? "runtime_state.json";
        this.runtimeStateModelsDirName = runtimeStateModelsDirName ?? "runtime_state_models";
    }

    public string GetRuntimeStatePath()
    {
        return Path.Combine(persistentRootPath, runtimeStateFileName);
    }

    public string GetRuntimeStateModelsDirPath()
    {
        return Path.Combine(persistentRootPath, runtimeStateModelsDirName);
    }

    public bool TrySave(RuntimeState state, out string path, out string error)
    {
        path = GetRuntimeStatePath();
        error = string.Empty;
        if (state == null)
        {
            error = "runtime_state_null";
            return false;
        }

        try
        {
            File.WriteAllText(path, JsonConvert.SerializeObject(state, Formatting.Indented), Encoding.UTF8);
            return true;
        }
        catch (Exception ex)
        {
            error = "save_runtime_state_failed";
            Debug.LogError($"❌ RuntimeStatePersistence.TrySave failed: {ex}");
            return false;
        }
    }

    public bool TryLoad(out RuntimeState state, out string path, out string error)
    {
        state = null;
        path = GetRuntimeStatePath();
        error = string.Empty;

        if (!File.Exists(path))
        {
            error = "runtime_state_not_found";
            return false;
        }

        try
        {
            state = JsonConvert.DeserializeObject<RuntimeState>(File.ReadAllText(path, Encoding.UTF8));
            if (state == null)
            {
                error = "runtime_state_parse_failed";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = "load_runtime_state_failed";
            Debug.LogError($"❌ RuntimeStatePersistence.TryLoad failed: {ex}");
            return false;
        }
    }

    public int SnapshotRuntimeModelFiles(
        RuntimeState state,
        IReadOnlyDictionary<string, string> loadedModelPaths,
        IEnumerable<string> loadedModelNames)
    {
        if (state == null)
        {
            return 0;
        }

        state.model_files ??= new List<string>();
        state.model_file_entries ??= new List<RuntimeModelFile>();
        state.model_files.Clear();
        state.model_file_entries.Clear();

        string snapshotDir = GetRuntimeStateModelsDirPath();
        Directory.CreateDirectory(snapshotDir);
        foreach (var oldFile in Directory.GetFiles(snapshotDir))
        {
            File.Delete(oldFile);
        }

        var filesToCopy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string nameTxt = Path.Combine(persistentRootPath, "name.txt");
        if (File.Exists(nameTxt))
        {
            filesToCopy.Add(nameTxt);
            state.model_file_entries.Add(new RuntimeModelFile
            {
                model_name = "name_mapping",
                file_name = "name.txt",
                source_path = nameTxt,
                snapshot_name = "name.txt"
            });
        }

        var rootObjByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in Directory.GetFiles(persistentRootPath, "*.obj"))
        {
            string key = Path.GetFileNameWithoutExtension(candidate);
            if (!rootObjByName.ContainsKey(key))
            {
                rootObjByName[key] = candidate;
            }
        }

        var modelNames = (loadedModelNames ?? Array.Empty<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var modelName in modelNames)
        {
            string resolved = null;
            if (loadedModelPaths != null &&
                loadedModelPaths.TryGetValue(modelName, out var sourcePath) &&
                File.Exists(sourcePath))
            {
                resolved = sourcePath;
            }
            else
            {
                string exact = Path.Combine(persistentRootPath, modelName + ".obj");
                if (File.Exists(exact))
                {
                    resolved = exact;
                }
                else if (rootObjByName.TryGetValue(modelName, out var byNamePath))
                {
                    resolved = byNamePath;
                }
            }

            if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
            {
                continue;
            }

            filesToCopy.Add(resolved);
            string fileName = Path.GetFileName(resolved);
            state.model_file_entries.Add(new RuntimeModelFile
            {
                model_name = modelName,
                file_name = fileName,
                source_path = resolved,
                snapshot_name = fileName
            });
        }

        int copied = 0;
        foreach (var src in filesToCopy)
        {
            if (!File.Exists(src))
            {
                continue;
            }

            string fileName = Path.GetFileName(src);
            string dst = Path.Combine(snapshotDir, fileName);
            File.Copy(src, dst, true);
            state.model_files.Add(fileName);
            copied++;
        }
        return copied;
    }

    public int RestoreRuntimeModelFiles(
        RuntimeState state,
        Action<string> onNameMappingTxt,
        Action<string, string> onObjModelFile)
    {
        if (state == null)
        {
            return 0;
        }

        string snapshotDir = GetRuntimeStateModelsDirPath();
        int loaded = 0;

        List<RuntimeModelFile> entries;
        if (state.model_file_entries != null && state.model_file_entries.Count > 0)
        {
            entries = state.model_file_entries
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.file_name))
                .OrderBy(e => string.Equals(e.file_name, "name.txt", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();
        }
        else
        {
            entries = (state.model_files ?? new List<string>())
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => new RuntimeModelFile
                {
                    model_name = Path.GetFileNameWithoutExtension(f).ToLowerInvariant(),
                    file_name = Path.GetFileName(f),
                    source_path = string.Empty,
                    snapshot_name = Path.GetFileName(f),
                })
                .OrderBy(e => string.Equals(e.file_name, "name.txt", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();
        }

        foreach (var entry in entries)
        {
            string full = ResolveRuntimeModelFilePath(entry, snapshotDir);
            if (!File.Exists(full))
            {
                Debug.LogWarning($"⚠️ Runtime state model file missing: file={entry.file_name}, source={entry.source_path}, snapshot={entry.snapshot_name}");
                continue;
            }

            if (entry.file_name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(Path.GetFileName(entry.file_name), "name.txt", StringComparison.OrdinalIgnoreCase))
                {
                    onNameMappingTxt?.Invoke(full);
                    loaded++;
                }
                continue;
            }

            if (entry.file_name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
            {
                onObjModelFile?.Invoke(full, Path.GetFileName(entry.file_name));
                loaded++;
            }
        }

        return loaded;
    }

    private static string ResolveRuntimeModelFilePath(RuntimeModelFile entry, string snapshotDir)
    {
        if (entry == null)
        {
            return string.Empty;
        }
        if (!string.IsNullOrWhiteSpace(entry.source_path) && File.Exists(entry.source_path))
        {
            return entry.source_path;
        }

        string snap = !string.IsNullOrWhiteSpace(entry.snapshot_name)
            ? Path.Combine(snapshotDir, entry.snapshot_name)
            : string.Empty;
        if (!string.IsNullOrWhiteSpace(snap) && File.Exists(snap))
        {
            return snap;
        }

        string byName = Path.Combine(snapshotDir, entry.file_name ?? string.Empty);
        if (File.Exists(byName))
        {
            return byName;
        }

        return string.Empty;
    }
}
