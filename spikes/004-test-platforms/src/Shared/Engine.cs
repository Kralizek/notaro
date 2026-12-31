// Stub engine shared by every route, so that wrapped and standalone runs agree on identities and evidence.
// Evidence is keyed by part identity only: there is NO fingerprint, and the folder below is NOT a proposed store.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Notaro.Spike;

internal static class Engine
{
    public static JsonObject Identify(JsonObject source, string root)
    {
        var part = source.Parent is null ? source : source.DeepClone().AsObject();
        string project = (string)part["project"]!;
        if (Path.IsPathRooted(project)) project = Path.GetRelativePath(root, project).Replace('\\', '/');
        part["project"] = project;
        string key = $"{project}|{part["tfm"]}|{part["configuration"]}|{part["platform"]}";
        part["key"] = key;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key + "|" + part["settings"]!.ToJsonString()));
        part["id"] = Convert.ToHexString(hash).ToLowerInvariant()[..16];
        return part;
    }

    // Only an execution that ran to completion, ran at least one test and agrees with its process result is definitive.
    public static string Outcome(JsonObject part)
    {
        if ((string)part["decision"]! == "reuse") return "reused";
        if (part["total"] is null) return "incomplete";
        if ((bool?)part["aborted"] == true) return "aborted";
        int total = (int)part["total"]!, failed = (int)part["failed"]!;
        if (failed > 0) return "failed";
        if ((bool?)part["processSucceeded"] != true) return "operational-error";
        return total - (int)part["skipped"]! == 0 ? "no-tests" : "succeeded";
    }
}

/// <summary>One file per part, replaced atomically, so independent processes never rewrite each other's entries.</summary>
internal sealed class EvidenceFolder(string state)
{
    private readonly string _folder = Path.Combine(state, "evidence");

    public bool Contains(string id)
    {
        string path = Path.Combine(_folder, id + ".json");
        if (!File.Exists(path)) return false;
        try { return (string?)JsonNode.Parse(File.ReadAllText(path))?["id"] == id; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return false; } // damaged evidence is no evidence
    }

    public void Record(JsonObject part, string by) => Files.Replace(Path.Combine(_folder, part["id"] + ".json"), new JsonObject
    {
        ["id"] = (string)part["id"]!, ["project"] = (string)part["project"]!, ["tfm"] = (string)part["tfm"]!, ["by"] = by,
    });

    public bool Remove(string id)
    {
        string path = Path.Combine(_folder, id + ".json");
        if (!File.Exists(path)) return false; // also covers a folder nobody has created yet, for which Delete would throw
        File.Delete(path);
        return true;
    }
}

internal static class Files
{
    public static void Replace(string path, JsonObject content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporary, content.ToJsonString());
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>
/// Standalone engine. It has no notion of an invocation: a part is concluded as soon as its own observers have reported.
/// In process, the unfinished part lives in a file, because the observers are different processes. In the local
/// coordinator it lives in memory. The journal exists only so that experiments can see what was decided.
/// </summary>
internal sealed class LocalEngine(string root, string state, string host, Dictionary<string, JsonObject>? memory = null)
{
    private readonly EvidenceFolder _evidence = new(state);
    private string PendingPath(string handle) => Path.Combine(state, "pending", handle + ".json");

    public JsonObject Handle(JsonObject m)
    {
        string type = (string)m["type"]!;
        if (Environment.GetEnvironmentVariable("NOTARO_SPIKE_FAULT") == type) throw new IOException($"injected fault in '{type}'");
        switch (type)
        {
            case "peek":
            {
                (string decision, _) = Decide(Engine.Identify(m["part"]!.AsObject(), root), m);
                return new JsonObject { ["decision"] = decision };
            }

            case "begin":
            {
                Sweep();
                JsonObject part = Engine.Identify(m["part"]!.AsObject(), root);
                (string decision, string reason) = Decide(part, m);
                string handle = Guid.NewGuid().ToString("N");
                part["decision"] = decision;
                part["reason"] = reason;
                part["partial"] = m["partial"] is not null;
                part["owner"] = (int?)m["owner"] ?? 0;
                part["host"] = host;
                if (decision == "execute") Save(handle, part);
                Journal(handle, part, decision == "reuse" ? "reused" : "begun", "none");
                return new JsonObject { ["id"] = handle, ["decision"] = decision, ["reason"] = reason };
            }

            case "complete":
            {
                string handle = (string?)m["id"] ?? "";
                if (Load(handle) is not { } part) return new JsonObject { ["ok"] = true };
                foreach ((string key, JsonNode? value) in m) // the owner stays the process that began the part, not a short-lived observer
                    if (key is not ("type" or "id" or "owner")) part[key] = value?.DeepClone();
                string outcome = Engine.Outcome(part), evidence = "none";
                bool attestable = (bool)part["attest"]! && !(bool)part["partial"]!;
                // A definitive failure is acted on at once: VSTest runs no further target after a failed run.
                if (outcome == "failed" && attestable && _evidence.Remove((string)part["id"]!)) part["invalidated"] = true;
                if (part["invalidated"] is not null) evidence = "invalidated";
                if (part["processSucceeded"] is null) { Save(handle, part); }
                else
                {
                    if (outcome == "succeeded" && attestable) { _evidence.Record(part, host); evidence = "recorded"; }
                    Forget(handle);
                }
                Journal(handle, part, part["processSucceeded"] is null && outcome != "failed" ? "observed" : outcome, evidence);
                return new JsonObject { ["ok"] = true, ["outcome"] = outcome };
            }

            default:
                return new JsonObject { ["error"] = "unknown message" };
        }
    }

    public int Unfinished { get { Sweep(); return memory?.Count ?? 0; } }

    private (string, string) Decide(JsonObject part, JsonObject m)
    {
        if (!(bool)part["attest"]!) return ("execute", "opted-out"); // before any evidence is looked at
        if ((string?)m["partial"] is { } partial) return ("execute", "partial: " + partial);
        if ((bool?)m["force"] == true) return ("execute", "force");
        if (!_evidence.Contains((string)part["id"]!)) return ("execute", "miss");
        // MTP must know about reuse before launch; evidence that appeared since then comes too late for this run.
        return (bool?)m["mayReuse"] == false ? ("execute", (string?)m["obstacle"] ?? "evidence appeared after planning") : ("reuse", "hit");
    }

    private JsonObject? Load(string handle) =>
        memory is not null ? memory.GetValueOrDefault(handle)
        : File.Exists(PendingPath(handle)) ? JsonNode.Parse(File.ReadAllText(PendingPath(handle)))!.AsObject() : null;

    private void Save(string handle, JsonObject part)
    {
        if (memory is not null) memory[handle] = part; else Files.Replace(PendingPath(handle), part);
    }

    private void Forget(string handle)
    {
        if (memory is not null) memory.Remove(handle); else File.Delete(PendingPath(handle));
    }

    // Parts whose owner died without finishing are dropped, never concluded.
    private void Sweep()
    {
        string[] handles = memory is not null ? [.. memory.Keys]
            : Directory.Exists(Path.Combine(state, "pending")) ? [.. Directory.GetFiles(Path.Combine(state, "pending"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f))] : [];
        foreach (string handle in handles)
            try { if (Load(handle) is { } part && !Alive((int)part["owner"]!)) Forget(handle); }
            catch (Exception e) when (e is IOException or JsonException) { }
    }

    private static bool Alive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private void Journal(string handle, JsonObject part, string outcome, string evidence)
    {
        JsonObject entry = part.DeepClone().AsObject();
        entry["outcome"] = outcome;
        entry["evidence"] = evidence;
        Files.Replace(Path.Combine(state, "journal", handle + ".json"), entry);
    }
}
