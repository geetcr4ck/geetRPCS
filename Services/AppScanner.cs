/**
 * geetRPCS - PC scan for Manage Apps (Windows only)
 * Runs ONLY when the user clicks "Scan PC" in Manage Apps; nothing scans on
 * launch or in the background. Looks at windowed running processes, Start
 * menu shortcuts and installed programs (Uninstall registry keys, App Paths),
 * reads them locally and sends nothing anywhere. The result drives the
 * optional All / Detected filter and the opt-in suggestions list.
 *
 * Not linked by the Linux build: it uses the registry, Win32 and shell COM.
 */
/*
 * Copyright (c) 2026 geetcr4ck
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using geetRPCS.Models;
using Microsoft.Win32;

namespace geetRPCS.Services
{
    /// <summary>Where a program was found, most trustworthy first (a Start
    /// menu shortcut names a real program; Installed is used for matching but
    /// never suggested on its own).</summary>
    internal enum ProgramSource { StartMenu = 0, Running = 1, Installed = 2 }

    /// <summary>One executable found on this PC.</summary>
    internal sealed class DetectedProgram
    {
        /// <summary>File name without ".exe": the form TaskbarWatcher reports.</summary>
        public string ExeName { get; set; }
        public string DisplayName { get; set; }
        public string ExePath { get; set; }
        public bool IsRunning { get; set; }
        public ProgramSource Source { get; set; }
    }

    internal static class AppScanner
    {
        /// <summary>Executables that host other apps. Matching them by exe name
        /// alone would mislabel (python.exe is "Orange Data Mining" in
        /// apps.json), so a match also needs the shortcut/display name.</summary>
        private static readonly HashSet<string> GenericHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "python", "pythonw", "py", "java", "javaw", "node", "electron", "cmd", "powershell", "pwsh",
            "conhost", "explorer", "rundll32", "dllhost", "msiexec", "wscript", "cscript", "mshta", "wsl",
        };

        private static readonly string[] NoiseExeFragments =
        {
            "unins", "uninstall", "setup", "install", "update", "updater", "crash", "report", "helper",
            "elevat", "service", "bootstrap", "notification", "vshost", "redist", "repair", "diagnos",
            "squirrel", "webview", "cefsharp", "registration", "activation", "licens",
        };

        private static readonly string[] NoiseNameFragments =
        {
            "uninstall", "readme", "read me", "release notes", "documentation", "manual", "license",
            "website", "help", "support", "changelog", "what's new", "safe mode", "troubleshoot", "debug",
        };

        /// <summary>Scans this PC on a background thread and returns every
        /// program found, merged by exe name.</summary>
        public static Task<List<DetectedProgram>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var found = new List<DetectedProgram>();
                found.AddRange(Safe(EnumerateRunning));
                ct.ThrowIfCancellationRequested();
                found.AddRange(Safe(EnumerateStartMenu));
                ct.ThrowIfCancellationRequested();
                found.AddRange(Safe(EnumerateInstalled));
                var merged = Merge(found);
                LogService.Log($"PC scan: {found.Count} candidates, {merged.Count} programs in {sw.ElapsedMilliseconds}ms",
                    "INFO", "AppScanner");
                return merged;
            }, ct);
        }

        private static IEnumerable<DetectedProgram> Safe(Func<IEnumerable<DetectedProgram>> source)
        {
            try { return source().ToList(); }
            catch (Exception ex)
            {
                LogService.Log($"Scan source failed: {ex.Message}", "WARN", "AppScanner");
                return Array.Empty<DetectedProgram>();
            }
        }

        // ------------------------------------------------------------------
        // Pure logic (unit-tested)
        // ------------------------------------------------------------------

        /// <summary>One entry per exe name: running wins, and the label of the
        /// most trustworthy source is kept. Generic hosts are not merged: each
        /// named candidate (several shortcuts launching python.exe) is kept on
        /// its own so it can match its own product; unnamed ones are dropped.</summary>
        internal static List<DetectedProgram> Merge(IEnumerable<DetectedProgram> found)
        {
            var all = (found ?? Enumerable.Empty<DetectedProgram>())
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.ExeName)).ToList();
            var byExe = new Dictionary<string, DetectedProgram>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in all)
            {
                if (GenericHosts.Contains(p.ExeName)) continue; // kept per shortcut below
                if (!byExe.TryGetValue(p.ExeName, out var cur))
                {
                    byExe[p.ExeName] = new DetectedProgram
                    {
                        ExeName = p.ExeName, DisplayName = p.DisplayName, ExePath = p.ExePath,
                        IsRunning = p.IsRunning, Source = p.Source,
                    };
                    continue;
                }
                cur.IsRunning |= p.IsRunning;
                if (string.IsNullOrEmpty(cur.ExePath)) cur.ExePath = p.ExePath;
                bool better = p.Source < cur.Source;
                if (!string.IsNullOrWhiteSpace(p.DisplayName) && (better || string.IsNullOrWhiteSpace(cur.DisplayName)))
                    cur.DisplayName = p.DisplayName;
                if (better) cur.Source = p.Source;
            }
            var result = byExe.Values.ToList();
            result.AddRange(all.Where(p => GenericHosts.Contains(p.ExeName) && !string.IsNullOrWhiteSpace(p.DisplayName)));
            return result;
        }

        /// <summary>The program that one of these entries (one product, maybe
        /// several executables) matches, preferring a running one; null when
        /// none is on this PC.</summary>
        internal static DetectedProgram FindMatch(IEnumerable<AppConfig> entries, IReadOnlyList<DetectedProgram> programs)
        {
            if (entries == null || programs == null) return null;
            DetectedProgram hit = null;
            foreach (var app in entries)
                foreach (var p in programs)
                {
                    if (!Matches(app, p)) continue;
                    if (hit == null || (p.IsRunning && !hit.IsRunning)) hit = p;
                    if (hit.IsRunning) return hit;
                }
            return hit;
        }

        /// <summary>Programs worth offering as custom apps: not matched by any
        /// database or custom entry, not noise, and seen running or in the Start
        /// menu (installed-only entries are mostly components). One per name.</summary>
        internal static List<DetectedProgram> Suggestions(IReadOnlyList<DetectedProgram> programs, IEnumerable<AppConfig> database)
        {
            var apps = (database ?? Enumerable.Empty<AppConfig>()).Where(a => !string.IsNullOrEmpty(a?.Process)).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<DetectedProgram>();
            foreach (var p in programs ?? (IReadOnlyList<DetectedProgram>)Array.Empty<DetectedProgram>())
            {
                if (p.Source == ProgramSource.Installed || IsNoise(p)) continue;
                if (apps.Any(a => Matches(a, p))) continue;
                if (!seen.Add(p.ExeName)) continue;
                list.Add(p);
            }
            return list
                .OrderByDescending(p => p.IsRunning)
                .ThenBy(p => FriendlyName(p), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static string FriendlyName(DetectedProgram p)
            => !string.IsNullOrWhiteSpace(p?.DisplayName) ? p.DisplayName.Trim() : p?.ExeName ?? "";

        /// <summary>Same process-match semantics as TaskbarWatcher (exact by
        /// default, or contains/startswith/endswith/regex), plus the generic-host
        /// guard described on GenericHosts.</summary>
        internal static bool Matches(AppConfig app, DetectedProgram p)
        {
            if (app == null || p == null || string.IsNullOrEmpty(app.Process) || string.IsNullOrEmpty(p.ExeName))
                return false;
            string exe = p.ExeName;
            bool processMatch;
            string mode = app.ProcessMatchMode;
            if (string.IsNullOrEmpty(mode) || mode.Equals("exact", StringComparison.OrdinalIgnoreCase))
                processMatch = exe.Equals(app.Process, StringComparison.OrdinalIgnoreCase);
            else if (mode.Equals("contains", StringComparison.OrdinalIgnoreCase))
                processMatch = exe.IndexOf(app.Process, StringComparison.OrdinalIgnoreCase) >= 0;
            else if (mode.Equals("startswith", StringComparison.OrdinalIgnoreCase))
                processMatch = exe.StartsWith(app.Process, StringComparison.OrdinalIgnoreCase);
            else if (mode.Equals("endswith", StringComparison.OrdinalIgnoreCase))
                processMatch = exe.EndsWith(app.Process, StringComparison.OrdinalIgnoreCase);
            else if (mode.Equals("regex", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    processMatch = (app.ProcessRegex ?? new System.Text.RegularExpressions.Regex(
                        app.Process, System.Text.RegularExpressions.RegexOptions.IgnoreCase)).IsMatch(exe);
                }
                catch { processMatch = false; }
            }
            else processMatch = false;
            if (!processMatch) return false;
            if (!GenericHosts.Contains(exe)) return true;

            // Generic host: the program's own name must mention the product.
            string firstWord = (app.AppName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return !string.IsNullOrEmpty(firstWord)
                && !string.IsNullOrWhiteSpace(p.DisplayName)
                && p.DisplayName.IndexOf(firstWord, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>True for uninstallers, updaters, Windows components, hosts,
        /// docs links and geetRPCS/Discord themselves.</summary>
        internal static bool IsNoise(DetectedProgram p)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.ExeName)) return true;
            string exe = p.ExeName.ToLowerInvariant();
            if (GenericHosts.Contains(exe)) return true;
            if (exe.StartsWith("geetrpcs") || exe == "discord" || exe.StartsWith("discordptb")
                || exe.StartsWith("discordcanary")) return true;
            foreach (var f in NoiseExeFragments) if (exe.Contains(f)) return true;
            string name = (p.DisplayName ?? "").ToLowerInvariant();
            foreach (var f in NoiseNameFragments) if (name.Contains(f)) return true;
            if (!string.IsNullOrEmpty(p.ExePath))
            {
                string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrEmpty(winDir)
                    && p.ExePath.StartsWith(winDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        // ------------------------------------------------------------------
        // Windows sources
        // ------------------------------------------------------------------
        private static IEnumerable<DetectedProgram> EnumerateRunning()
        {
            var list = new List<DetectedProgram>();
            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    try
                    {
                        if (proc.Id == Environment.ProcessId || proc.SessionId == 0) continue;
                        if (proc.MainWindowHandle == IntPtr.Zero) continue; // background-only process
                        string path = QueryImagePath(proc.Id);
                        list.Add(new DetectedProgram
                        {
                            ExeName = proc.ProcessName,
                            ExePath = path,
                            DisplayName = DescribeExe(path),
                            IsRunning = true,
                            Source = ProgramSource.Running,
                        });
                    }
                    catch { /* exited / access denied */ }
                }
            }
            return list;
        }

        private static IEnumerable<DetectedProgram> EnumerateStartMenu()
        {
            var roots = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
            };
            var list = new List<DetectedProgram>();
            foreach (var root in roots.Where(Directory.Exists))
            {
                IEnumerable<string> links;
                try { links = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).ToList(); }
                catch { continue; }
                foreach (var lnk in links)
                {
                    string target = ResolveShortcut(lnk);
                    if (string.IsNullOrEmpty(target)
                        || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        || !File.Exists(target)) continue;
                    list.Add(new DetectedProgram
                    {
                        ExeName = Path.GetFileNameWithoutExtension(target),
                        ExePath = target,
                        DisplayName = Path.GetFileNameWithoutExtension(lnk),
                        Source = ProgramSource.StartMenu,
                    });
                }
            }
            return list;
        }

        private static IEnumerable<DetectedProgram> EnumerateInstalled()
        {
            var list = new List<DetectedProgram>();
            const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            const string appPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
            var hives = new (RegistryHive Hive, RegistryView View)[]
            {
                (RegistryHive.LocalMachine, RegistryView.Registry64),
                (RegistryHive.LocalMachine, RegistryView.Registry32),
                (RegistryHive.CurrentUser, RegistryView.Default),
            };
            foreach (var (hive, view) in hives)
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using (var un = baseKey.OpenSubKey(uninstall))
                    {
                        if (un != null)
                            foreach (var sub in un.GetSubKeyNames())
                            {
                                try
                                {
                                    using var k = un.OpenSubKey(sub);
                                    if (k == null) continue;
                                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                                    if (k.GetValue("ParentKeyName") != null) continue;
                                    string name = k.GetValue("DisplayName") as string;
                                    if (string.IsNullOrWhiteSpace(name)) continue;
                                    string icon = CleanPath(k.GetValue("DisplayIcon") as string);
                                    if (icon != null && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(icon))
                                        list.Add(Installed(icon, name));
                                    string loc = CleanPath(k.GetValue("InstallLocation") as string);
                                    if (loc != null && Directory.Exists(loc))
                                        foreach (var exe in Directory.EnumerateFiles(loc, "*.exe", SearchOption.TopDirectoryOnly).Take(40))
                                            list.Add(Installed(exe, name));
                                }
                                catch { }
                            }
                    }
                    using (var ap = baseKey.OpenSubKey(appPaths))
                    {
                        if (ap != null)
                            foreach (var sub in ap.GetSubKeyNames())
                            {
                                try
                                {
                                    using var k = ap.OpenSubKey(sub);
                                    string path = CleanPath(k?.GetValue(null) as string);
                                    if (path != null && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                                        list.Add(Installed(path, null));
                                }
                                catch { }
                            }
                    }
                }
                catch { }
            }
            return list;
        }

        private static DetectedProgram Installed(string exePath, string name) => new DetectedProgram
        {
            ExeName = Path.GetFileNameWithoutExtension(exePath),
            ExePath = exePath,
            DisplayName = name,
            Source = ProgramSource.Installed,
        };

        /// <summary>"\"C:\x\app.exe\",0" → C:\x\app.exe (null when empty).</summary>
        internal static string CleanPath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = Environment.ExpandEnvironmentVariables(raw.Trim());
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                s = end > 0 ? s.Substring(1, end - 1) : s.Trim('"');
            }
            int comma = s.LastIndexOf(',');
            if (comma > 0 && int.TryParse(s.Substring(comma + 1).Trim(), out _)) s = s.Substring(0, comma);
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }

        private static string DescribeExe(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                string d = info.FileDescription;
                if (string.IsNullOrWhiteSpace(d)) d = info.ProductName;
                return string.IsNullOrWhiteSpace(d) ? null : d.Trim();
            }
            catch { return null; }
        }

        // ----- Win32 / COM helpers -----
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder buffer, ref int size);

        private static string QueryImagePath(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLinkCoClass { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            // Remaining members are never called; declaring only the first
            // vtable slot is valid for IUnknown-based COM interop.
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        }

        private static string ResolveShortcut(string lnkPath)
        {
            object link = null;
            try
            {
                link = new ShellLinkCoClass();
                ((IPersistFile)link).Load(lnkPath, 0 /* STGM_READ */);
                var sb = new StringBuilder(1024);
                ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0x4 /* SLGP_RAWPATH */);
                string path = sb.ToString();
                return string.IsNullOrWhiteSpace(path) ? null : Environment.ExpandEnvironmentVariables(path);
            }
            catch { return null; }
            finally
            {
                if (link != null) try { Marshal.FinalReleaseComObject(link); } catch { }
            }
        }
    }
}
