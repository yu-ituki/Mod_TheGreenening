using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace TheGreenening.Patcher;

internal static class Program
{
    private const string ModAssemblyName = "TheGreenening.Optimizer.dll";
    private const string ConfigFileName = "optimizer.json";
    private const string MarkerTypeName = "TheGreeneningOptimizerPatchMarker";

    private static int Main(string[] args)
    {
        try
        {
            bool restore = args.Any(a => a.Equals("--restore", StringComparison.OrdinalIgnoreCase));
            string? gameDir = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));

            if (string.IsNullOrWhiteSpace(gameDir))
            {
                gameDir = AutoDetectGameDir();
            }

            if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            {
                Console.Error.WriteLine("[Error] Game directory not found.");
                Console.Error.WriteLine("Usage: TheGreenening.Patcher.exe \"<path to The Greenening folder>\" [--restore]");
                return 1;
            }

            string dataDir = Path.Combine(gameDir, "data_The Greenening_windows_x86_64");
            string dllPath = Path.Combine(dataDir, "The Greenening.dll");
            string backupPath = dllPath + ".orig";
            string depsPath = Path.Combine(dataDir, "The Greenening.deps.json");
            string depsBackupPath = depsPath + ".orig";
            string modDestPath = Path.Combine(dataDir, ModAssemblyName);
            string cfgDestPath = Path.Combine(gameDir, ConfigFileName);

            if (!File.Exists(dllPath))
            {
                Console.Error.WriteLine("[Error] Target DLL not found in selected folder.");
                return 1;
            }

            if (restore)
            {
                return Restore(dllPath, backupPath, depsPath, depsBackupPath, modDestPath, cfgDestPath);
            }

            string modSrcPath = Path.Combine(AppContext.BaseDirectory, ModAssemblyName);
            if (!File.Exists(modSrcPath))
            {
                Console.Error.WriteLine("[Error] " + ModAssemblyName + " not found next to patcher.");
                return 1;
            }

            if (!File.Exists(backupPath))
            {
                File.Copy(dllPath, backupPath, overwrite: false);
                Console.WriteLine("[OK] Created backup: The Greenening.dll.orig");
            }

            if (File.Exists(depsPath) && !File.Exists(depsBackupPath))
            {
                File.Copy(depsPath, depsBackupPath, overwrite: false);
                Console.WriteLine("[OK] Created backup: The Greenening.deps.json.orig");
            }

            File.Copy(modSrcPath, modDestPath, overwrite: true);
            Console.WriteLine("[OK] Installed " + ModAssemblyName);

            if (File.Exists(depsBackupPath))
            {
                PatchDepsJson(depsBackupPath, depsPath);
                Console.WriteLine("[OK] Updated The Greenening.deps.json");
            }

            string cfgSrcPath = Path.Combine(AppContext.BaseDirectory, ConfigFileName);
            if (File.Exists(cfgSrcPath) && !File.Exists(cfgDestPath))
            {
                File.Copy(cfgSrcPath, cfgDestPath, overwrite: false);
                Console.WriteLine("[OK] Created default " + ConfigFileName);
            }

            PatchAssembly(backupPath, dllPath, modDestPath, dataDir);
            Console.WriteLine("[OK] Successfully applied The Greenening Optimizer!");
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine("[Error] Access denied. Please close 'The Greenening' completely and try again.");
            return 2;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine("[Error] File is in use or cannot be accessed: " + ex.Message);
            Console.Error.WriteLine("Please close 'The Greenening' completely and try again.");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[Error] " + ex.Message);
            return 1;
        }
    }

    private static int Restore(string dllPath, string backupPath, string depsPath, string depsBackupPath, string modDestPath, string cfgDestPath)
    {
        if (File.Exists(backupPath))
        {
            File.Copy(backupPath, dllPath, overwrite: true);
            Console.WriteLine("[OK] Restored original The Greenening.dll from backup.");
        }
        else
        {
            Console.WriteLine("[Info] No DLL backup file found.");
        }

        if (File.Exists(depsBackupPath))
        {
            File.Copy(depsBackupPath, depsPath, overwrite: true);
            Console.WriteLine("[OK] Restored original The Greenening.deps.json from backup.");
        }

        if (File.Exists(modDestPath))
        {
            File.Delete(modDestPath);
            Console.WriteLine("[OK] Removed " + ModAssemblyName);
        }

        if (File.Exists(cfgDestPath))
        {
            Console.WriteLine("[Info] Kept user config: " + ConfigFileName);
        }

        return 0;
    }

    private static void PatchDepsJson(string sourceDepsPath, string destDepsPath)
    {
        string text = File.ReadAllText(sourceDepsPath);
        if (text.Contains(ModAssemblyName, StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(destDepsPath, text);
            return;
        }
        const string needle = "\"The Greenening.dll\": {}";
        int idx = text.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0)
        {
            throw new InvalidOperationException("Could not locate 'The Greenening.dll' runtime entry in deps.json.");
        }
        string replacement = "\"The Greenening.dll\": {},\n          \"" + ModAssemblyName + "\": {}";
        string patched = text.Substring(0, idx) + replacement + text.Substring(idx + needle.Length);
        File.WriteAllText(destDepsPath, patched);
    }

    private static string? AutoDetectGameDir()
    {
        var candidates = new List<string>
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory
        };

        // Detect Steam libraries via SteamPath from Windows Registry (no hardcoded personal paths)
        string? steamPath = QuerySteamPathFromRegistry();
        if (!string.IsNullOrWhiteSpace(steamPath) && Directory.Exists(steamPath))
        {
            candidates.Add(Path.Combine(steamPath, "steamapps", "common", "The Greenening"));
            string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                try
                {
                    string vdf = File.ReadAllText(vdfPath);
                    foreach (Match m in Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\""))
                    {
                        string libPath = m.Groups[1].Value.Replace("\\\\", "\\");
                        candidates.Add(Path.Combine(libPath, "steamapps", "common", "The Greenening"));
                    }
                }
                catch { }
            }
        }

        // Standard default Steam paths across common drives
        foreach (string drive in new[] { "C", "D", "E", "F" })
        {
            candidates.Add($@"{drive}:\Program Files (x86)\Steam\steamapps\common\The Greenening");
            candidates.Add($@"{drive}:\Program Files\Steam\steamapps\common\The Greenening");
            candidates.Add($@"{drive}:\SteamLibrary\steamapps\common\The Greenening");
            candidates.Add($@"{drive}:\Steam\steamapps\common\The Greenening");
        }

        foreach (string c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(Path.Combine(c, "TheGreenening.exe")))
                return c;
        }
        return null;
    }

    private static string? QuerySteamPathFromRegistry()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "reg.exe",
                Arguments = @"query HKCU\Software\Valve\Steam /v SteamPath",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc == null) return null;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            var m = Regex.Match(output, @"SteamPath\s+REG_SZ\s+(.+)");
            if (m.Success)
            {
                return m.Groups[1].Value.Trim().Replace('/', '\\');
            }
        }
        catch { }
        return null;
    }

    private static void PatchAssembly(string sourceDll, string outputDll, string modDllPath, string dataDir)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(dataDir);

        var readerParams = new ReaderParameters
        {
            AssemblyResolver = resolver,
            ReadSymbols = false
        };

        using var modAsm = AssemblyDefinition.ReadAssembly(modDllPath, readerParams);
        using var gameAsm = AssemblyDefinition.ReadAssembly(sourceDll, readerParams);
        var module = gameAsm.MainModule;

        var modType = modAsm.MainModule.GetType("TheGreenening.Optimizer.OptimizerMod")
            ?? throw new InvalidOperationException("OptimizerMod type not found.");

        MethodReference ImportModMethod(string name) =>
            module.ImportReference(modType.Methods.First(m => m.Name == name));

        // 1. Main._Ready() -> OptimizerMod.OnMainReady(this)
        {
            var m = FindMethod(module, "Main", "_Ready", 0);
            var il = m.Body.GetILProcessor();
            var first = m.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(first, il.Create(OpCodes.Call, ImportModMethod("OnMainReady")));
        }

        // 2. Main._Process(double) -> OptimizerMod.OnMainProcess(this, delta)
        {
            var m = FindMethod(module, "Main", "_Process", 1);
            var il = m.Body.GetILProcessor();
            var first = m.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
            il.InsertBefore(first, il.Create(OpCodes.Call, ImportModMethod("OnMainProcess")));
        }

        // 3. GameSettings.ApplyQualityLevel(QualityLevelData) -> postfix OptimizerMod.OnAfterApplyQualityLevel(this)
        {
            var m = FindMethod(module, "GameSettings", "ApplyQualityLevel", 1);
            var il = m.Body.GetILProcessor();
            var rets = m.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
            var hook = ImportModMethod("OnAfterApplyQualityLevel");
            foreach (var r in rets)
            {
                il.InsertBefore(r, il.Create(OpCodes.Ldarg_0));
                il.InsertBefore(r, il.Create(OpCodes.Call, hook));
            }
        }

        // 4. GroundRenderer.Init(FogState) -> postfix OptimizerMod.OnGroundInit(this)
        {
            var m = FindMethod(module, "GroundRenderer", "Init", 1);
            var il = m.Body.GetILProcessor();
            var hook = ImportModMethod("OnGroundInit");
            foreach (var r in m.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
            {
                il.InsertBefore(r, il.Create(OpCodes.Ldarg_0));
                il.InsertBefore(r, il.Create(OpCodes.Call, hook));
            }
        }

        // 4b. GroundRenderer.SetFullyGreen() / SetFullyBlack() -> OptimizerMod.OnGroundFill(this, true/false)
        {
            var hook = ImportModMethod("OnGroundFill");
            var mGreen = FindMethod(module, "GroundRenderer", "SetFullyGreen", 0);
            {
                var il = mGreen.Body.GetILProcessor();
                var first = mGreen.Body.Instructions[0];
                il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
                il.InsertBefore(first, il.Create(OpCodes.Ldc_I4_1));
                il.InsertBefore(first, il.Create(OpCodes.Call, hook));
            }
            var mBlack = FindMethod(module, "GroundRenderer", "SetFullyBlack", 0);
            {
                var il = mBlack.Body.GetILProcessor();
                var first = mBlack.Body.Instructions[0];
                il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
                il.InsertBefore(first, il.Create(OpCodes.Ldc_I4_0));
                il.InsertBefore(first, il.Create(OpCodes.Call, hook));
            }
        }

        // 4c. GroundRenderer.OnFogStateChanged(int, int, float) -> if (OnFastFogPixel(this, x, y, health)) return;
        {
            var m = FindMethod(module, "GroundRenderer", "OnFogStateChanged", 3);
            var il = m.Body.GetILProcessor();
            var first = m.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_2));
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_3));
            il.InsertBefore(first, il.Create(OpCodes.Call, ImportModMethod("OnFastFogPixel")));
            il.InsertBefore(first, il.Create(OpCodes.Brfalse_S, first));
            il.InsertBefore(first, il.Create(OpCodes.Ret));
        }

        // 5. GroundRenderer._Process(double) -> prefix throttle + postfix OnAfterGroundProcess(this)
        {
            var m = FindMethod(module, "GroundRenderer", "_Process", 1);
            var il = m.Body.GetILProcessor();
            var postHook = ImportModMethod("OnAfterGroundProcess");
            foreach (var r in m.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
            {
                var ldarg0 = il.Create(OpCodes.Ldarg_0);
                var callPost = il.Create(OpCodes.Call, postHook);
                il.InsertBefore(r, ldarg0);
                il.InsertBefore(r, callPost);
                // Redirect any branch targeting 'ret' to jump to 'ldarg0' so postfix always runs
                foreach (var instr in m.Body.Instructions)
                {
                    if (instr.Operand == r)
                    {
                        instr.Operand = ldarg0;
                    }
                }
            }
            InsertBoolGuardReturnVoid(m, ImportModMethod("ShouldUpdateGroundTexture"), returnWhenTrue: false);
        }

        // 6. DiscoManager.UpdateSilhouettes(Texture2D) -> if (!ShouldUpdateSilhouettes(tex)) return;
        {
            var m = FindMethod(module, "DiscoManager", "UpdateSilhouettes", 1);
            var il = m.Body.GetILProcessor();
            var first = m.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_1));
            il.InsertBefore(first, il.Create(OpCodes.Call, ImportModMethod("ShouldUpdateSilhouettes")));
            il.InsertBefore(first, il.Create(OpCodes.Brtrue_S, first));
            il.InsertBefore(first, il.Create(OpCodes.Ret));
        }

        // 7. IngameUI.UpdateUI() -> if (InterceptIngameUiUpdate()) return;
        {
            var m = FindMethod(module, "IngameUI", "UpdateUI", 0);
            InsertBoolGuardReturnVoid(m, ImportModMethod("InterceptIngameUiUpdate"), returnWhenTrue: true);
        }

        // 8. WaterEffects.SpawnHitGroundEffect(Vector3, float, float) -> if (!AllowHitGroundEffect()) return;
        {
            var m = FindMethod(module, "WaterEffects", "SpawnHitGroundEffect", 3);
            InsertBoolGuardReturnVoid(m, ImportModMethod("AllowHitGroundEffect"), returnWhenTrue: false);
        }

        // 9. ResourceNumbers.SpawnResourceNumber(Vector3, ResourceType, float, NumberSize, bool) -> if (!AllowResourceNumber((int)size)) return;
        {
            var m = FindMethod(module, "ResourceNumbers", "SpawnResourceNumber", 5);
            var il = m.Body.GetILProcessor();
            var first = m.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldarg_S, m.Parameters[3]));
            il.InsertBefore(first, il.Create(OpCodes.Call, ImportModMethod("AllowResourceNumber")));
            il.InsertBefore(first, il.Create(OpCodes.Brtrue_S, first));
            il.InsertBefore(first, il.Create(OpCodes.Ret));
        }

        // 10. UpgradeScreen._Process(double) -> throttle call to UpdateElements()
        {
            var m = FindMethod(module, "UpgradeScreen", "_Process", 1);
            GuardInstanceZeroArgCall(m, "UpdateElements", ImportModMethod("ShouldUpdateUpgradeElements"));
        }

        // 11. Garden._Process(double) -> throttle call to UpdateResources()
        {
            var m = FindMethod(module, "Garden", "_Process", 1);
            GuardInstanceZeroArgCall(m, "UpdateResources", ImportModMethod("ShouldUpdateGardenUi"));
        }

        // 12. FogState.GetUV(Vector3) -> OptimizerMod.FastGetUV(this.groundRenderer, worldPos)
        {
            var fogStateType = module.GetType("FogState")
                ?? throw new InvalidOperationException("Type 'FogState' not found.");
            var grField = fogStateType.Fields.First(f => f.Name == "groundRenderer");
            var m = FindMethod(module, "FogState", "GetUV", 1);
            m.Body.Instructions.Clear();
            m.Body.Variables.Clear();
            m.Body.ExceptionHandlers.Clear();
            var il = m.Body.GetILProcessor();
            il.Append(il.Create(OpCodes.Ldarg_0));
            il.Append(il.Create(OpCodes.Ldfld, grField));
            il.Append(il.Create(OpCodes.Ldarg_1));
            il.Append(il.Create(OpCodes.Call, ImportModMethod("FastGetUV")));
            il.Append(il.Create(OpCodes.Ret));
        }

        // 13. ObjectPool<T>.Return(T) -> O(1) swap-remove via OptimizerMod.FastPoolRemove<T>
        {
            var poolType = module.GetType("ObjectPool`1")
                ?? throw new InvalidOperationException("Type 'ObjectPool`1' not found.");
            var m = poolType.Methods.First(mm => mm.Name == "Return" && mm.Parameters.Count == 1);
            var ins = m.Body.Instructions;
            // Find the Contains call and the Remove call
            var containsCall = ins.FirstOrDefault(i => i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference mr && mr.Name == "Contains");
            var removeCall = ins.FirstOrDefault(i => i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference mr && mr.Name == "Remove");
            if (containsCall != null && removeCall != null)
            {
                var fastRemoveDef = modType.Methods.First(mm => mm.Name == "FastPoolRemove");
                var fastRemoveRef = module.ImportReference(fastRemoveDef);
                var genericFastRemove = new GenericInstanceMethod(fastRemoveRef);
                genericFastRemove.GenericArguments.Add(poolType.GenericParameters[0]);

                // Replace Contains with FastPoolRemove<T> (returns bool, already removes)
                containsCall.OpCode = OpCodes.Call;
                containsCall.Operand = genericFastRemove;

                // Remove the redundant activeObjects.Remove(obj) sequence:
                // ldarg.0; ldfld activeObjects; ldarg.1; callvirt Remove; pop
                int rIdx = ins.IndexOf(removeCall);
                if (rIdx >= 3 && ins[rIdx - 3].OpCode == OpCodes.Ldarg_0 &&
                    ins[rIdx - 2].OpCode == OpCodes.Ldfld &&
                    ins[rIdx - 1].OpCode == OpCodes.Ldarg_1 &&
                    rIdx + 1 < ins.Count && ins[rIdx + 1].OpCode == OpCodes.Pop)
                {
                    var il = m.Body.GetILProcessor();
                    var toRemove = new[] { ins[rIdx - 3], ins[rIdx - 2], ins[rIdx - 1], ins[rIdx], ins[rIdx + 1] };
                    foreach (var instr in toRemove) il.Remove(instr);
                }
            }
        }

        // Add marker type
        var marker = new TypeDefinition("", MarkerTypeName,
            TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed,
            module.TypeSystem.Object);
        module.Types.Add(marker);

        string tempOut = outputDll + ".tmp";
        gameAsm.Write(tempOut);
        gameAsm.Dispose();
        File.Move(tempOut, outputDll, overwrite: true);
    }

    private static MethodDefinition FindMethod(ModuleDefinition module, string typeName, string methodName, int paramCount)
    {
        var type = module.GetType(typeName)
            ?? throw new InvalidOperationException($"Type '{typeName}' not found.");
        return type.Methods.FirstOrDefault(m => m.Name == methodName && m.Parameters.Count == paramCount)
            ?? throw new InvalidOperationException($"Method '{typeName}.{methodName}({paramCount})' not found.");
    }

    private static void InsertBoolGuardReturnVoid(MethodDefinition m, MethodReference boolHook, bool returnWhenTrue)
    {
        var il = m.Body.GetILProcessor();
        var first = m.Body.Instructions[0];
        il.InsertBefore(first, il.Create(OpCodes.Call, boolHook));
        il.InsertBefore(first, il.Create(returnWhenTrue ? OpCodes.Brfalse_S : OpCodes.Brtrue_S, first));
        il.InsertBefore(first, il.Create(OpCodes.Ret));
    }

    private static void GuardInstanceZeroArgCall(MethodDefinition m, string targetMethodName, MethodReference boolHook)
    {
        var ins = m.Body.Instructions;
        for (int i = 1; i < ins.Count; i++)
        {
            if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                ins[i].Operand is MethodReference mr && mr.Name == targetMethodName &&
                ins[i - 1].OpCode == OpCodes.Ldarg_0)
            {
                var il = m.Body.GetILProcessor();
                var ldarg0 = ins[i - 1];
                var afterCall = ins[i].Next;
                il.InsertBefore(ldarg0, il.Create(OpCodes.Call, boolHook));
                il.InsertBefore(ldarg0, il.Create(OpCodes.Brfalse_S, afterCall));
                return;
            }
        }
        throw new InvalidOperationException($"Call to '{targetMethodName}' not found in '{m.FullName}'.");
    }
}
