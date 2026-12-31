/**
 * geetRPCS - Keyboard Shortcuts manager (code-behind).
 * One row per HotkeyCatalog action. Clicking the shortcut field starts
 * recording: the next non-modifier key together with the held modifiers
 * becomes the new shortcut. Esc cancels, Backspace/Delete removes. A
 * combination is refused when it would hijack plain typing, duplicates
 * another geetRPCS action, or Windows reports another program owns it.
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
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using geetRPCS.Models;
using geetRPCS.Services;

namespace geetRPCS.UI.Modern
{
    /// <summary>What the manager needs from the app (Program implements it).</summary>
    internal interface IHotkeyHost
    {
        Dictionary<string, string> Load();
        void Save(Dictionary<string, string> map);
        bool Sound { get; set; }
        /// <summary>False when another program already registered the combination.</summary>
        bool IsAvailable(HotkeyGesture gesture);
    }

    internal sealed class HotkeyRowViewModel : INotifyPropertyChanged
    {
        private HotkeyGesture? _gesture;
        private bool _isRecording, _canReset, _statusIsError;
        private string _status, _recordingText;

        public HotkeyRowViewModel(HotkeyAction action, string name, string description)
        {
            Action = action;
            Name = name;
            Description = description;
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise(params string[] names)
        {
            foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }

        public HotkeyAction Action { get; }
        public string Id => Action.Id;
        public string Name { get; }
        public string Description { get; }
        /// <summary>"Default: Ctrl+Alt+P" or "Off by default", shown under the name.</summary>
        public string DefaultText { get; set; }
        public string FieldTip { get; set; }
        public string ResetTip { get; set; }
        public string RemoveTip { get; set; }
        public string NotSetText { get; set; } = "Not set";

        public HotkeyGesture? Gesture
        {
            get => _gesture;
            set
            {
                _gesture = value;
                Raise(nameof(Gesture), nameof(Keycaps), nameof(IsSet), nameof(ShowKeycaps), nameof(ShowFieldText), nameof(FieldText));
            }
        }
        public IReadOnlyList<string> Keycaps => _gesture?.Parts ?? (IReadOnlyList<string>)Array.Empty<string>();
        public bool IsSet => _gesture.HasValue;

        public bool IsRecording
        {
            get => _isRecording;
            set { _isRecording = value; Raise(nameof(IsRecording), nameof(ShowKeycaps), nameof(ShowFieldText), nameof(FieldText)); }
        }
        public string RecordingText
        {
            get => _recordingText;
            set { _recordingText = value; Raise(nameof(RecordingText), nameof(FieldText)); }
        }
        public bool ShowKeycaps => !_isRecording && IsSet;
        public bool ShowFieldText => !ShowKeycaps;
        public string FieldText => _isRecording ? _recordingText : NotSetText;

        public bool CanReset
        {
            get => _canReset;
            set { _canReset = value; Raise(nameof(CanReset)); }
        }

        public string Status => _status;
        public bool StatusIsError => _statusIsError;
        public bool HasStatus => !string.IsNullOrEmpty(_status);
        public void SetStatus(string text, bool isError)
        {
            _status = text;
            _statusIsError = isError;
            Raise(nameof(Status), nameof(StatusIsError), nameof(HasStatus));
        }
    }

    public partial class HotkeyManagerWindow : Window
    {
        private readonly IHotkeyHost _host;
        private readonly Dictionary<string, string> _map;
        private readonly List<HotkeyRowViewModel> _rows;
        private HotkeyRowViewModel _recording;
        private bool _loadingSound;

        internal IReadOnlyList<HotkeyRowViewModel> Rows => _rows;

        internal HotkeyManagerWindow(IHotkeyHost host)
        {
            InitializeComponent();
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _map = _host.Load() ?? new Dictionary<string, string>();
            var L = LanguageManager.Current;

            Title = L.HkWindowTitle ?? "geetRPCS — Keyboard shortcuts";
            HeaderTitle.Text = L.HkTitle ?? "Keyboard shortcuts";
            HeaderSubtitle.Text = L.HkSubtitle
                ?? "geetRPCS listens for these everywhere in Windows, so other programs can't use the same keys. Click a shortcut to change it, or remove the ones you don't need to free those keys.";
            PausedNote.Text = L.HkPausedNote
                ?? "Your shortcuts are switched off while this window is open, and come back when you close it.";
            SoundCheck.Content = L.HkSound ?? "Beep when a shortcut is used";
            RestoreButton.Content = L.HkRestoreDefaults ?? "Restore defaults";
            RemoveAllButton.Content = L.HkRemoveAll ?? "Remove all";
            DoneButton.Content = L.BtnClose ?? "Close";

            _rows = HotkeyCatalog.Actions.Select(a => new HotkeyRowViewModel(a, ActionName(a), ActionDescription(a))
            {
                DefaultText = DefaultText(a),
                FieldTip = L.HkFieldTip ?? "Click, then press the new key combination",
                ResetTip = L.HkResetTip ?? "Restore the default shortcut",
                RemoveTip = L.HkRemoveTip ?? "Remove this shortcut",
                NotSetText = L.HkNotSet ?? "Not set — click to add",
            }).ToList();
            RowList.ItemsSource = _rows;
            RefreshRows();

            _loadingSound = true;
            SoundCheck.IsChecked = _host.Sound;
            _loadingSound = false;

            try { Icon = GetWindowIcon(); } catch { }
            PreviewKeyDown += OnPreviewKeyDown;
            Deactivated += (s, e) => StopRecording();
            Loaded += (s, e) => { try { WindowActivation.ForceForeground(this); } catch { } };
        }

        private static string ActionName(HotkeyAction a)
        {
            var L = LanguageManager.Current;
            return a.Id switch
            {
                HotkeyCatalog.Pause => L.HkActionPause,
                HotkeyCatalog.Private => L.HkActionPrivate,
                HotkeyCatalog.Preview => L.HkActionPreview,
                HotkeyCatalog.Reload => L.HkActionReload,
                HotkeyCatalog.Stats => L.HkActionStats,
                HotkeyCatalog.ManageApps => L.HkActionManage,
                _ => null
            } ?? a.Name;
        }

        private static string ActionDescription(HotkeyAction a)
        {
            var L = LanguageManager.Current;
            string desc = a.Id switch
            {
                HotkeyCatalog.Pause => L.HkDescPause,
                HotkeyCatalog.Private => L.HkDescPrivate,
                HotkeyCatalog.Preview => L.HkDescPreview,
                HotkeyCatalog.Reload => L.HkDescReload,
                HotkeyCatalog.Stats => L.HkDescStats,
                HotkeyCatalog.ManageApps => L.HkDescManage,
                _ => null
            } ?? a.Description;
            return desc;
        }

        private static string DefaultText(HotkeyAction a)
        {
            var L = LanguageManager.Current;
            return a.Default != null
                ? string.Format(L.HkDefaultIs ?? "Default: {0}", a.Default)
                : (L.HkNoDefault ?? "Off by default");
        }

        private void RefreshRows()
        {
            var resolved = HotkeyCatalog.Resolve(_map);
            foreach (var r in _rows)
            {
                r.Gesture = resolved.TryGetValue(r.Id, out var g) ? g : null;
                // Reset is offered when the binding differs from the default
                // (changed or removed); a default-less action can only be removed.
                r.CanReset = r.Action.Default != null && HotkeyCatalog.IsCustomized(r.Id, _map);
            }
        }

        private void Save() => _host.Save(new Dictionary<string, string>(_map));

        // ------------------------------------------------------------------
        // Row buttons
        // ------------------------------------------------------------------
        private static HotkeyRowViewModel RowOf(object sender) => (sender as FrameworkElement)?.DataContext as HotkeyRowViewModel;

        private void OnFieldClick(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null) return;
            if (_recording == row) { StopRecording(); return; }
            StartRecording(row);
        }

        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null) return;
            StopRecording();
            HotkeyCatalog.TryParse(row.Action.Default, out var def);
            string clash = row.Action.Default != null ? HotkeyCatalog.FindDuplicate(row.Id, def, _map) : null;
            if (clash != null)
            {
                row.SetStatus(string.Format(LanguageManager.Current.HkDuplicate ?? "{0} is already used by “{1}”.",
                    def, ActionName(HotkeyCatalog.Find(clash))), true);
                return;
            }
            _map.Remove(row.Id);
            Save();
            RefreshRows();
            row.SetStatus(LanguageManager.Current.HkRestored ?? "Default restored.", false);
        }

        private void OnRemoveClick(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null) return;
            StopRecording();
            Remove(row);
        }

        private void Remove(HotkeyRowViewModel row)
        {
            HotkeyCatalog.Set(_map, row.Id, null);
            Save();
            RefreshRows();
            row.SetStatus(LanguageManager.Current.HkRemoved ?? "Removed — these keys are free for other programs.", false);
        }

        private void OnRestoreDefaultsClick(object sender, RoutedEventArgs e)
        {
            StopRecording();
            _map.Clear();
            Save();
            RefreshRows();
            foreach (var r in _rows) r.SetStatus(null, false);
        }

        private void OnRemoveAllClick(object sender, RoutedEventArgs e)
        {
            StopRecording();
            foreach (var r in _rows) HotkeyCatalog.Set(_map, r.Id, null);
            Save();
            RefreshRows();
            foreach (var r in _rows) r.SetStatus(null, false);
        }

        private void OnSoundChanged(object sender, RoutedEventArgs e)
        {
            if (_loadingSound) return;
            _host.Sound = SoundCheck.IsChecked == true;
        }

        private void OnDoneClick(object sender, RoutedEventArgs e) => Close();

        // ------------------------------------------------------------------
        // Recording
        // ------------------------------------------------------------------
        private void StartRecording(HotkeyRowViewModel row)
        {
            StopRecording();
            _recording = row;
            row.RecordingText = LanguageManager.Current.HkPress ?? "Press keys… (Esc cancels, Backspace removes)";
            row.SetStatus(null, false);
            row.IsRecording = true;
            Keyboard.Focus(this);
        }

        private void StopRecording()
        {
            if (_recording == null) return;
            _recording.IsRecording = false;
            _recording = null;
        }

        private static bool IsModifier(Key k) => k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

        private static int CurrentModifiers()
        {
            var m = Keyboard.Modifiers;
            int flags = 0;
            if (m.HasFlag(ModifierKeys.Control)) flags |= HotkeyGesture.ModControl;
            if (m.HasFlag(ModifierKeys.Alt)) flags |= HotkeyGesture.ModAlt;
            if (m.HasFlag(ModifierKeys.Shift)) flags |= HotkeyGesture.ModShift;
            if (m.HasFlag(ModifierKeys.Windows) || Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin))
                flags |= HotkeyGesture.ModWin;
            return flags;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_recording == null)
            {
                if (e.Key == Key.Escape) { Close(); e.Handled = true; }
                return;
            }

            e.Handled = true; // while recording, every key belongs to the recorder
            var row = _recording;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            int mods = CurrentModifiers();

            if (IsModifier(key))
            {
                // Live feedback while the user is still holding modifiers.
                var held = new HotkeyGesture(mods, 0).Parts.Take(Math.Max(0, new HotkeyGesture(mods, 0).Parts.Count - 1));
                row.RecordingText = string.Join(" + ", held) + " + …";
                return;
            }
            if (mods == 0 && key == Key.Escape) { StopRecording(); return; }
            if (mods == 0 && (key == Key.Back || key == Key.Delete)) { StopRecording(); Remove(row); return; }

            int vk = KeyInterop.VirtualKeyFromKey(key);
            var gesture = new HotkeyGesture(mods, vk);
            var L = LanguageManager.Current;
            switch (HotkeyCatalog.Validate(gesture))
            {
                case HotkeyProblem.NeedsModifier:
                    row.SetStatus(L.HkNeedsModifier ?? "Hold Ctrl, Alt or Win together with the key, so normal typing isn't blocked.", true);
                    return;
                case HotkeyProblem.UnsupportedKey:
                    row.SetStatus(L.HkUnsupported ?? "That key can't be used for a shortcut. Try a letter, number or F-key.", true);
                    return;
            }
            string clash = HotkeyCatalog.FindDuplicate(row.Id, gesture, _map);
            if (clash != null)
            {
                row.SetStatus(string.Format(L.HkDuplicate ?? "{0} is already used by “{1}”.", gesture, ActionName(HotkeyCatalog.Find(clash))), true);
                return;
            }
            if (!_host.IsAvailable(gesture))
            {
                row.SetStatus(string.Format(L.HkTaken ?? "{0} is already taken by another program. Try a different combination.", gesture), true);
                return;
            }

            HotkeyCatalog.Set(_map, row.Id, gesture);
            Save();
            StopRecording();
            RefreshRows();
            row.SetStatus(string.Format(L.HkSaved ?? "Saved: {0}", gesture), false);
        }

        private static ImageSource GetWindowIcon()
        {
            string iconPath = Utils.AppPaths.IconPath;
            if (!File.Exists(iconPath)) return null;
            using var icon = new System.Drawing.Icon(iconPath);
            var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (src.CanFreeze) src.Freeze();
            return src;
        }
    }
}
