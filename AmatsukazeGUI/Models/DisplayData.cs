using Amatsukaze.Components;
using Amatsukaze.Server;
using EncoderFilterHelp = Amatsukaze.Shared.EncoderFilterHelp;
using Livet;
using Livet.Commands;
using Livet.EventListeners;
using Microsoft.Win32;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace Amatsukaze.Models
{
    // nullを値として使いたい場合、WPFだとコンボボックスで選択できなかったり等、
    // 通常の値とは挙動が変わってしまうので、null用のオブジェクトを定義
    public class NullValue {
        public static readonly NullValue Value = new NullValue();
        public static readonly NullValue[] Array = new NullValue[] { Value };

        public override bool Equals(object obj)
        {
            // どのNullValueオブジェクトも同じ
            return obj is NullValue;
        }
        public override int GetHashCode()
        {
            return 0;
        }
    }

    public class SimpleDisplayConsole : ConsoleTextBase
    {
        public DisplaySetting Setting { get; private set; }
        public SimpleDisplayConsole(DisplaySetting displaySetting)
        {
            Setting = displaySetting;
        }

        #region TextLines変更通知プロパティ
        private ObservableCollection<string> _TextLines = new ObservableCollection<string>();

        public ObservableCollection<string> TextLines {
            get { return _TextLines; }
            set {
                if (_TextLines == value)
                    return;
                _TextLines = value;
                RaisePropertyChanged("LastLine");
                RaisePropertyChanged();
            }
        }

        public string LastLine {
            get {
                return TextLines.LastOrDefault();
            }
        }
        #endregion

        public override void OnAddLine(string text)
        {
            if (TextLines.Count > 800)
            {
                TextLines.RemoveAt(0);
            }
            TextLines.Add(text);
            RaisePropertyChanged("LastLine");
        }

        public override void OnReplaceLine(string text)
        {
            if (TextLines.Count == 0)
            {
                TextLines.Add(text);
            }
            else
            {
                TextLines[TextLines.Count - 1] = text;
            }
            RaisePropertyChanged("LastLine");
        }

        public void SetTextLines(List<string> lines)
        {
            Clear();
            TextLines.Clear();
            foreach (var s in lines)
            {
                TextLines.Add(s);
            }
            RaisePropertyChanged("LastLine");
        }
    }

    public class DisplayConsole : SimpleDisplayConsole
    {
        public int Id { get; set; }
        public DisplayConsole(DisplaySetting displaySetting)
            : base(displaySetting)
        { }

        #region Phase変更通知プロパティ
        private ResourcePhase _Phase;

        public ResourcePhase Phase {
            get { return _Phase; }
            set {
                if (_Phase == value)
                    return;
                _Phase = value;
                RaisePropertyChanged("PhaseString");
                RaisePropertyChanged();
            }
        }

        public string PhaseString {
            get {
                switch (Phase)
                {
                    case ResourcePhase.TSAnalyze:
                        return "TS解析";
                    case ResourcePhase.CMAnalyze:
                        return "CM解析";
                    case ResourcePhase.Filter:
                        return "映像解析";
                    case ResourcePhase.Encode:
                        return "エンコード";
                    case ResourcePhase.Mux:
                        return "Mux";
                    default:
                        return "";
                }
            }
        }
        #endregion

        #region Resource変更通知プロパティ
        private Resource _Resource;

        public Resource Resource {
            get { return _Resource; }
            set {
                if (_Resource == value)
                    return;
                _Resource = value;
                RaisePropertyChanged("CPU");
                RaisePropertyChanged("HDD");
                RaisePropertyChanged("GPU");
                RaisePropertyChanged("GpuIndex");
                RaisePropertyChanged();
            }
        }

        public int CPU { get { return _Resource?.Req.CPU ?? 0; } }
        public int HDD { get { return _Resource?.Req.HDD ?? 0; } }
        public int GPU { get { return _Resource?.Req.GPU ?? 0; } }
        public int GpuIndex { get { return _Resource?.GpuIndex ?? -1; } }
        #endregion

        #region IsSuspended変更通知プロパティ
        private bool _IsSuspended;

        public bool IsSuspended {
            get { return _IsSuspended; }
            set { 
                if (_IsSuspended == value)
                    return;
                _IsSuspended = value;
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class DisplayQueueItem : NotificationObject
    {
        public ClientModel Parent { get; set; }

        #region Model変更通知プロパティ
        private QueueItem _Model;

        public QueueItem Model
        {
            get { return _Model; }
            set
            {
                if (_Model == value)
                    return;
                _Model = value;
                // 全プロパティ変更
                RaisePropertyChanged(string.Empty);
            }
        }
        #endregion

        public bool IsComplete { get { return Model.State == QueueState.Complete; } }
        // 通常とテストはエンコード完了の色を維持し、チェック・解析のみの完了を区別する。
        public bool IsCheckComplete => IsComplete && (Model.Mode is ProcMode.DrcsCheck or ProcMode.FilterAdjust);
        public bool IsCmAnalysisComplete => IsComplete && Model.Mode.HasCmAnalysis();
        private bool IsBatchMode => Model.Mode is ProcMode.Batch or ProcMode.AutoBatch;
        public bool CanOpenTrimAdjust => Model != null && IsComplete && (IsBatchMode || Model.Mode.HasCmAnalysis());
        public bool CanOpenFilterAdjust => Model != null && IsComplete && (IsBatchMode || Model.Mode.IsAnalysisOnly());
        public bool IsEncoding { get { return Model.State == QueueState.Encoding; } }
        public bool IsError { get { return Model.State == QueueState.Failed || Model.State == QueueState.PreFailed; } }
        public bool IsPending { get { return Model.State == QueueState.LogoPending; } }
        public bool IsPreFailed { get { return Model.State == QueueState.PreFailed; } }
        public bool IsCanceled { get { return Model.State == QueueState.Canceled; } }
        public bool IsTooSmall { get { return IsPreFailed && Model.FailReason.Contains("映像が小さすぎます"); } }
        public string TsTimeString {
            get {
                return Model.TsTime == DateTime.MinValue
                    ? "不明"
                    : Model.TsTime.ToString("yyyy年MM月dd日", CultureInfo.InvariantCulture);
            }
        }
        public string ServiceString { get { return Model.ServiceName + "(" + Model.ServiceId + ")"; } }

        public string OutDir {
            get {
                return Path.GetDirectoryName(_Model.DstPath);
            }
        }

        public TimeSpan Elapsed
        {
            get
            {
                if(Model.EncodeStart == DateTime.MinValue)
                {
                    return new TimeSpan();
                }
                return DateTime.Now - Model.EncodeStart;
            }
        }

        public string GenreString
        {
            get {
                if (Model.Genre == null) return "";
                return string.Join(", ", 
                    Model.Genre.Select(s => SubGenre.GetFromItem(s)?.FullName).Where(s => s != null));
            }
        }

        public string VideoSizeString
        {
            get { return Model.ImageWidth + "x" + Model.ImageHeight; }
        }

        public string StateString
        {
            get
            {
                switch (Model.State)
                {
                    case QueueState.Queue: return "待ち";
                    case QueueState.Encoding:
                        switch (Model.Mode)
                        {
                            case ProcMode.FilterAdjust:
                                return "TS解析中→" + (Model.ConsoleId + 1);
                            case ProcMode.TrimAdjust:
                            case ProcMode.CMCheck:
                                return "CM解析中→" + (Model.ConsoleId + 1);
                            case ProcMode.DrcsCheck:
                                return "DRCSチェック中→" + (Model.ConsoleId + 1);
                        }
                        return "エンコード中→" + (Model.ConsoleId + 1);
                    case QueueState.Failed: return "失敗";
                    case QueueState.PreFailed: return "失敗";
                    case QueueState.LogoPending: return "ペンディング";
                    case QueueState.Canceled: return "キャンセル";
                    case QueueState.Complete: return "完了";
                }
                return "不明";
            }
        }

        public string StateDetailText
        {
            get
            {
                var detail = string.IsNullOrWhiteSpace(Model.FailReason) ? "" : Model.FailReason.Trim();
                if (Model.State != QueueState.LogoPending)
                {
                    return string.IsNullOrWhiteSpace(detail) ? "" : " / " + detail;
                }
                var auto = GetAutoLogoDetailText();
                if (string.IsNullOrWhiteSpace(auto))
                {
                    return string.IsNullOrWhiteSpace(detail) ? "" : " / " + detail;
                }
                if (string.IsNullOrWhiteSpace(detail) || detail == auto)
                {
                    return " / " + auto;
                }
                return " / " + detail + " / " + auto;
            }
        }

        private string GetAutoLogoDetailText()
        {
            if (Model.AutoLogoInProgress)
            {
                return "自動ロゴ生成中";
            }
            if (Model.AutoLogoQueued)
            {
                return "自動ロゴ生成待ち";
            }
            if (string.IsNullOrWhiteSpace(Model.AutoLogoLastMessage))
            {
                return "";
            }
            if (Model.AutoLogoResult == AutoLogoResultState.Failed)
            {
                return "自動ロゴ生成失敗: " + Model.AutoLogoLastMessage;
            }
            return Model.AutoLogoLastMessage;
        }

        public string ModeString
        {
            get
            {
                return Amatsukaze.Shared.QueueSettingExtensions.GetProcModeDisplay((Amatsukaze.Shared.ProcMode)Model.Mode);
            }
        }

        public string ProfileLastUpdate
        {
            get
            {
                if(Model.Profile == null)
                {
                    return "";
                }
                if (Model.Profile.LastUpdate == DateTime.MinValue)
                {
                    return "";
                }
                var ts = DateTime.Now - Model.Profile.LastUpdate;
                if (ts.TotalMinutes <= 1)
                {
                    return "（" + ((int)ts.TotalSeconds).ToString() + "秒前に更新）";
                }
                if (ts.TotalHours <= 1)
                {
                    return "（" + ((int)ts.TotalMinutes).ToString() + "分前に更新）";
                }
                if (ts.TotalDays <= 1)
                {
                    return "（" + ((int)ts.TotalHours).ToString() + "時間前に更新）";
                }
                return "（" + ((int)ts.TotalDays).ToString() + "日前に更新）";
            }
        }

        public string TagString {
            get {
                return string.Join(" ", Model.Tags);
            }
        }

        #region Priority変更通知プロパティ
        public int Priority
        {
            get { return Model.Priority; }
            set
            {
                if (Model.Priority == value)
                    return;
                Model.Priority = value;
                Parent.Server.ChangeItem(new ChangeItemData()
                {
                    ChangeType = ChangeItemType.Priority,
                    ItemId = Model.Id,
                    Priority = value
                });
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class DisplayOutputMask : NotificationObject
    {
        public string Name { get; set; }
        public int Mask { get; set; }

        public override string ToString()
        {
            return Name;
        }
    }

    public abstract class DeinterlaceAlgorithmViewModel : ViewModel
    {
        public FilterSetting Data { get; set; }

        public abstract string Name { get; }
    }

    public class FilterD3DVPViewModel : DeinterlaceAlgorithmViewModel
    {
        public override string Name { get { return "D3DVP"; } }

        public static string[] GPUList { get; } = Server.ProfileSettingExtensions.D3DVPGPUList;

        #region GPU変更通知プロパティ
        public int GPU
        {
            get { return (int)Data.D3dvpGpu; }
            set {
                int idx = (value == -1) ? 0 : value;
                if (Data.D3dvpGpu == (D3DVPGPU)idx)
                    return;
                Data.D3dvpGpu = (D3DVPGPU)idx;
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class FilterQTGMCViewModel : DeinterlaceAlgorithmViewModel
    {
        public override string Name { get { return "QTGMC"; } }

        public static string[] PresetList { get; } = Server.ProfileSettingExtensions.QTGMCPresetList;

        #region Preset変更通知プロパティ
        public int Preset
        {
            get { return (int)Data.QtgmcPreset; }
            set
            {
                int idx = (value == -1) ? 0 : value;
                if (Data.QtgmcPreset == (QTGMCPreset)idx)
                    return;
                Data.QtgmcPreset = (QTGMCPreset)idx;
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class FilterKFMViewModel : DeinterlaceAlgorithmViewModel
    {
        public override string Name { get { return "KFM"; } }

        #region EnableNR変更通知プロパティ
        public bool EnableNR
        {
            get { return Data.KfmEnableNr; }
            set
            {
                if (Data.KfmEnableNr == value)
                    return;
                Data.KfmEnableNr = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableUCF変更通知プロパティ
        public bool EnableUCF
        {
            get { return Data.KfmEnableUcf; }
            set
            {
                if (Data.KfmEnableUcf == value)
                    return;
                Data.KfmEnableUcf = value;
                RaisePropertyChanged();
            }
        }
        #endregion
        public static string[] FPSList { get; } = Server.ProfileSettingExtensions.FilterFPSNameListKfm;

        #region SelectedFPS変更通知プロパティ
        public static FilterFPS[] FPSListData = Server.ProfileSettingExtensions.FilterFPSListKfm;
        public int SelectedFPS {
            get { return Array.IndexOf(FPSListData, Data.KfmFps); }
            set
            {
                int idx = (value == -1) ? 0 : value;
                if (Data.KfmFps == FPSListData[idx])
                    return;
                Data.KfmFps = FPSListData[idx];
                RaisePropertyChanged();
            }
        }
        #endregion

        public static string[] VFRFpsList {
            get { return Server.ProfileSettingExtensions.VFRFpsList; }
        }

        #region VFRFps変更通知プロパティ
        public int VFRFps {
            get { return Data.KfmVfr120fps ? 1 : 0; }
            set {
                bool newValue = (value == 1);
                if (Data.KfmVfr120fps == newValue)
                    return;
                Data.KfmVfr120fps = newValue;
                RaisePropertyChanged("VFRFps");
                RaisePropertyChanged("VFR120Fps");
            }
        }
        public bool VFR120Fps {
            get { return Data.KfmVfr120fps; }
            set {
                if (Data.KfmVfr120fps == value)
                    return;
                Data.KfmVfr120fps = value;
                RaisePropertyChanged("VFRFps");
                RaisePropertyChanged("VFR120Fps");
            }
        }
        #endregion
    }

    public class FilterYadifViewModel : DeinterlaceAlgorithmViewModel
    {
        public override string Name { get { return "Yadif"; } }

        public static string[] FPSList { get; } = Server.ProfileSettingExtensions.FilterFPSNameListYadif;

        #region SelectedFPS変更通知プロパティ
        public static FilterFPS[] FPSListData = Server.ProfileSettingExtensions.FilterFPSListYadif;
        public int SelectedFPS {
            get { return Array.IndexOf(FPSListData, Data.YadifFps); }
            set
            {
                int idx = (value == -1) ? 0 : value;
                if (Data.YadifFps == FPSListData[idx])
                    return;
                Data.YadifFps = FPSListData[idx];
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class FilterAutoVfrViewModel : DeinterlaceAlgorithmViewModel
    {
        public override string Name { get { return "AutoVfr"; } }

        #region NumParallel変更通知プロパティ
        public int NumParallel {
            get { return Data.AutoVfrParallel; }
            set { 
                if (Data.AutoVfrParallel == value)
                    return;
                Data.AutoVfrParallel = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableFast変更通知プロパティ
        public bool EnableFast {
            get { return Data.AutoVfrFast; }
            set { 
                if (Data.AutoVfrFast == value)
                    return;
                Data.AutoVfrFast = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Enable30F変更通知プロパティ
        public bool Enable30F {
            get { return Data.AutoVfr30F; }
            set { 
                if (Data.AutoVfr30F == value)
                    return;
                Data.AutoVfr30F = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Enable60F変更通知プロパティ
        public bool Enable60F {
            get { return Data.AutoVfr60F; }
            set { 
                if (Data.AutoVfr60F == value)
                    return;
                Data.AutoVfr60F = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Enable24A変更通知プロパティ
        public bool Enable24A {
            get { return Data.AutoVfr24A; }
            set { 
                if (Data.AutoVfr24A == value)
                    return;
                Data.AutoVfr24A = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Enable30A変更通知プロパティ
        public bool Enable30A {
            get { return Data.AutoVfr30A; }
            set { 
                if (Data.AutoVfr30A == value)
                    return;
                Data.AutoVfr30A = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableCrop変更通知プロパティ
        public bool EnableCrop {
            get { return Data.AutoVfrCrop; }
            set { 
                if (Data.AutoVfrCrop == value)
                    return;
                Data.AutoVfrCrop = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Skip変更通知プロパティ
        public int Skip {
            get { return Data.AutoVfrSkip; }
            set { 
                if (Data.AutoVfrSkip == value)
                    return;
                Data.AutoVfrSkip = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Ref変更通知プロパティ
        public int Ref {
            get { return Data.AutoVfrRef; }
            set { 
                if (Data.AutoVfrRef == value)
                    return;
                Data.AutoVfrRef = value;
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class DisplayResource : NotificationObject
    {
        private static readonly string[] PhaseNames = new string[]
        {
            "TS解析", "CM解析", "フィルタ映像解析", "エンコード", "Mux"
        };

        public static readonly int MAX = 5;

        public ProfileSetting Model { get; set; }
        public int Phase { get; set; }

        public ReqResource Resource {
            set {
                CPU = value.CPU;
                HDD = value.HDD;
                GPU = value.GPU;
            }
        }

        public string Name {
            get { return PhaseNames[Phase]; }
        }

        #region CPU変更通知プロパティ
        public int CPU {
            get { return Model.ReqResources[Phase].CPU; }
            set { 
                if (Model.ReqResources[Phase].CPU == value)
                    return;
                Model.ReqResources[Phase].CPU = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region HDD変更通知プロパティ
        public int HDD {
            get { return Model.ReqResources[Phase].HDD; }
            set { 
                if (Model.ReqResources[Phase].HDD == value)
                    return;
                Model.ReqResources[Phase].HDD = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region GPU変更通知プロパティ
        public int GPU {
            get { return Model.ReqResources[Phase].GPU; }
            set { 
                if (Model.ReqResources[Phase].GPU == value)
                    return;
                Model.ReqResources[Phase].GPU = value;
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class AudioFormatChangeModeItem
    {
        public int Value { get; set; }
        public string Name { get; set; }
    }

    public class FormatText
    {
        private StringBuilder builder = new StringBuilder();

        public void KeyValue(string key, string value)
        {
            builder.Append(key).Append(": ").Append(value).AppendLine();
        }
        public void KeyValue(string key, bool value)
        {
            builder.Append(key).Append(": ").Append(value ? "Yes" : "No").AppendLine();
        }
        public void KeyTable(string key, string value)
        {
            builder.Append(key).Append(": ").AppendLine();
            foreach (var line in value.
                Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).
                Where(s => string.IsNullOrWhiteSpace(s) == false).
                Select(s => "\t" + s))
                builder.Append(line).AppendLine();
        }
        public override string ToString()
        {
            return builder.ToString();
        }
    }

    public class DisplayFilterSetting : ViewModel
    {
        public string Name { get { return "AviSynthフィルタを設定"; } }

        public FilterSetting Data { get; private set; }

        public FilterKFMViewModel KFM { get; private set; }

        public FilterQTGMCViewModel QTGMC { get; private set; }

        public FilterD3DVPViewModel D3DVP { get; private set; }

        public FilterYadifViewModel Yadif { get; private set; }

        public FilterAutoVfrViewModel AutoVfr { get; private set; }

        public DeinterlaceAlgorithmViewModel[] DeinterlaceList { get; private set; }

        public ClientModel Model { get; private set; }

        public DisplayFilterSetting(FilterSetting data, ClientModel model)
        {
            Data = data;
            Model = model;

            KFM = new FilterKFMViewModel() { Data = data };
            D3DVP = new FilterD3DVPViewModel() { Data = data };
            QTGMC = new FilterQTGMCViewModel() { Data = data };
            Yadif = new FilterYadifViewModel() { Data = data };
            AutoVfr = new FilterAutoVfrViewModel() { Data = data };
            
            DeinterlaceList = new DeinterlaceAlgorithmViewModel[]
            {
                KFM, D3DVP, QTGMC, Yadif, AutoVfr
            };
        }

        // SVT-AV1入力ビット深度 (0=自動, 8, 10)
        public string[] SvtAv1BitDepthList { get; } = new string[]
        {
            "自動", "8", "10"
        };

        // ComboBox SelectedIndex 用 (0->自動, 1->8, 2->10)
        public int SvtAv1BitDepthInt
        {
            get
            {
                switch (Data.SvtAv1BitDepth)
                {
                    case 8: return 1;
                    case 10: return 2;
                    default: return 0;
                }
            }
            set
            {
                int idx = (value < 0) ? 0 : value;
                int bd = (idx == 1) ? 8 : (idx == 2) ? 10 : 0;
                if (Data.SvtAv1BitDepth == bd)
                    return;
                Data.SvtAv1BitDepth = bd;
                RaisePropertyChanged();
            }
        }

        #region EnableCUDA変更通知プロパティ
        public bool EnableCUDA
        {
            get { return Data.EnableCUDA; }
            set
            {
                if (Data.EnableCUDA == value)
                    return;
                Data.EnableCUDA = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableDeblock変更通知プロパティ
        public bool EnableDeblock
        {
            get { return Data.EnableDeblock; }
            set
            {
                if (Data.EnableDeblock == value)
                    return;
                Data.EnableDeblock = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        public static string[] DeblockQualityList { get; } = Server.ProfileSettingExtensions.DeblockQualityList;

        #region DeblockQuality変更通知プロパティ
        public static int[] DeblockQualityListData { get; } = Server.ProfileSettingExtensions.DeblockQualityListData;
        public int DeblockQuality {
            get { return Array.IndexOf(DeblockQualityListData, Data.DeblockQuality); }
            set {
                int idx = (value == -1) ? 0 : value;
                if (Data.DeblockQuality == DeblockQualityListData[idx])
                    return;
                Data.DeblockQuality = DeblockQualityListData[idx];
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DeblockStrength変更通知プロパティ
        public static string[] DeblockStrengthList { get; } = Server.ProfileSettingExtensions.DeblockStrengthList;

        public int DeblockStrength
        {
            get { return (int)Data.DeblockStrength; }
            set
            {
                if (Data.DeblockStrength == (DeblockStrength)value)
                    return;
                Data.DeblockStrength = (DeblockStrength)value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DeblockSharpen変更通知プロパティ
        public bool DeblockSharpen {
            get { return Data.DeblockSharpen; }
            set { 
                if (Data.DeblockSharpen == value)
                    return;
                Data.DeblockSharpen = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableDeinterlace変更通知プロパティ
        public bool EnableDeinterlace
        {
            get { return Data.EnableDeinterlace; }
            set
            {
                if (Data.EnableDeinterlace == value)
                    return;
                Data.EnableDeinterlace = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DeinterlaceAlgorithm変更通知プロパティ
        public int DeinterlaceAlgorithm
        {
            get { return (int)Data.DeinterlaceAlgorithm; }
            set
            {
                if (Data.DeinterlaceAlgorithm == (DeinterlaceAlgorithm)value)
                    return;
                Data.DeinterlaceAlgorithm = (DeinterlaceAlgorithm)value;
                RaisePropertyChanged();
                RaisePropertyChanged("SelectedDeinterlace");
            }
        }
        public DeinterlaceAlgorithmViewModel SelectedDeinterlace
        {
            get
            {
                return DeinterlaceList[(int)Data.DeinterlaceAlgorithm];
            }
        }
        #endregion

        #region EnableResize変更通知プロパティ
        public bool EnableResize
        {
            get { return Data.EnableResize; }
            set
            {
                if (Data.EnableResize == value)
                    return;
                Data.EnableResize = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ResizeWidth変更通知プロパティ
        public int ResizeWidth
        {
            get { return Data.ResizeWidth; }
            set
            {
                if (Data.ResizeWidth == value)
                    return;
                Data.ResizeWidth = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ResizeHeight変更通知プロパティ
        public int ResizeHeight
        {
            get { return Data.ResizeHeight; }
            set
            {
                if (Data.ResizeHeight == value)
                    return;
                Data.ResizeHeight = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableTemporalNR変更通知プロパティ
        public bool EnableTemporalNR
        {
            get { return Data.EnableTemporalNR; }
            set
            {
                if (Data.EnableTemporalNR == value)
                    return;
                Data.EnableTemporalNR = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableDeband変更通知プロパティ
        public bool EnableDeband
        {
            get { return Data.EnableDeband; }
            set
            {
                if (Data.EnableDeband == value)
                    return;
                Data.EnableDeband = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableEdgeLevel変更通知プロパティ
        public bool EnableEdgeLevel
        {
            get { return Data.EnableEdgeLevel; }
            set
            {
                if (Data.EnableEdgeLevel == value)
                    return;
                Data.EnableEdgeLevel = value;
                RaisePropertyChanged();
            }
        }
        #endregion
        
        #region CopyFilterTextCommand
        private ViewModelCommand _CopyFilterTextCommand;

        public ViewModelCommand CopyFilterTextCommand {
            get {
                if (_CopyFilterTextCommand == null)
                {
                    _CopyFilterTextCommand = new ViewModelCommand(CopyFilterText);
                }
                return _CopyFilterTextCommand;
            }
        }

        public void CopyFilterText()
        {
            try
            {
                Clipboard.SetText(AvsScriptCreator.FilterToString(Data, Model.Setting.Model, false));
            }
            catch { }
        }
        #endregion

        #region SetWidthHeightCommand
        private ListenerCommand<string> _SetWidthHeightCommand;

        public ListenerCommand<string> SetWidthHeightCommand {
            get {
                if (_SetWidthHeightCommand == null)
                {
                    _SetWidthHeightCommand = new ListenerCommand<string>(SetWidthHeight);
                }
                return _SetWidthHeightCommand;
            }
        }

        public void SetWidthHeight(string parameter)
        {
            var prms = parameter.Split('x');
            ResizeWidth = int.Parse(prms[0]);
            ResizeHeight = int.Parse(prms[1]);
        }
        #endregion

    }

    public class DisplayCustomFilter : ViewModel
    {
        public string Name { get { return "AviSynthカスタムフィルタを設定"; } }

        public ClientModel Model { get; set; }

        public ProfileSetting Data { get; set; }

        #region FilterPath変更通知プロパティ
        public string FilterPath
        {
            get { return string.IsNullOrEmpty(Data.FilterPath) ? "フィルタなし" : Data.FilterPath; }
            set
            {
                string val = (value == "フィルタなし") ? "" : value;
                if (Data.FilterPath == val)
                    return;
                Data.FilterPath = val;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PostFilterPath変更通知プロパティ
        public string PostFilterPath
        {
            get { return string.IsNullOrEmpty(Data.PostFilterPath) ? "フィルタなし" : Data.PostFilterPath; }
            set
            {
                string val = (value == "フィルタなし") ? "" : value;
                if (Data.PostFilterPath == val)
                    return;
                Data.PostFilterPath = val;
                RaisePropertyChanged();
            }
        }
        #endregion

    }

    public class DisplayNoFilter : ViewModel
    {
        public string Name { get { return "フィルタなし"; } }
    }

    public class DisplayEncoderFilterSetting : ViewModel
    {
        public EncoderFilterSetting Data { get; private set; }

        public string[] DeinterlaceList { get; } =
            new[] { "afs", "kfm", "nnedi", "yadif", "bwdif", "decomb", "ivtc" };
        public string[] DenoiseList { get; } =
            new[] { "pmd", "knn", "nlmeans", "hqdn3d", "denoise-dct", "smooth", "fft3d", "convolution3d", "msmooth" };
        public string[] EdgeList { get; } =
            new[] { "edgelevel", "unsharp", "warpsharp", "msharpen" };
        public string[] OutputDepthList { get; } = new[] { "8bit", "10bit" };

        // インターレース解除のパラメータ欄はアルゴリズムごとに別のComboBoxを用意する。
        // 1つのComboBoxでItemsSourceを差し替えると、WPFのSelectorが選択状態のリセットを
        // 遅延実行するため、こちらで設定したSelectedIndexが後から-1で上書きされて空欄になる。
        public string[] AfsPresetList { get; } =
            new[] { "default", "triple", "double", "anime", "cinema", "min_afterimg", "24fps", "30fps" };
        public string[] KfmModeList { get; } = new[] { "vfr", "60", "24" };
        public string[] DeintModeList { get; } = new[] { "normal", "bob" };

        // 出力ビット深度の設定元となるプロファイル（エンコーダ種別の参照用）
        private ProfileSetting Profile { get; set; }

        public DisplayEncoderFilterSetting(ProfileSetting profile)
        {
            Profile = profile;
            Data = profile.EncoderFilterSetting;
        }

        // ポップアップヘルプ（文言はEncoderFilterHelpでWebUIと共有）
        public string DeinterlaceToolTip { get { return EncoderFilterHelp.Deinterlace; } }

        public string DeinterlaceAlgorithmToolTip
        {
            get { return EncoderFilterHelp.DeinterlaceAlgorithm(Data.DeinterlaceAlgorithm.ToString()); }
        }

        public string DeinterlaceParamToolTip
        {
            get { return EncoderFilterHelp.DeinterlaceParam(Data.DeinterlaceAlgorithm.ToString()); }
        }

        public string DenoiseToolTip { get { return EncoderFilterHelp.Denoise; } }

        public string DenoiseAlgorithmToolTip
        {
            get { return EncoderFilterHelp.DenoiseAlgorithm(Data.DenoiseAlgorithm.ToString()); }
        }

        public string DenoiseValueToolTip
        {
            get { return EncoderFilterHelp.DenoiseValue(Data.DenoiseAlgorithm.ToString()); }
        }

        public string ResizeToolTip { get { return EncoderFilterHelp.Resize; } }

        public string EdgeEnhanceToolTip { get { return EncoderFilterHelp.EdgeEnhance; } }

        public string EdgeAlgorithmToolTip
        {
            get { return EncoderFilterHelp.EdgeAlgorithm(Data.EdgeAlgorithm.ToString()); }
        }

        public string DebandToolTip { get { return EncoderFilterHelp.Deband; } }

        // 出力ビット深度のポップアップヘルプ（エンコーダ種別で内容が変わる）
        public string OutputDepthToolTip
        {
            get
            {
                return EncoderFilterHelp.OutputDepth(
                    Profile != null && Profile.EncoderType == EncoderType.SVTAV1);
            }
        }

        // エンコーダ種別の変更をポップアップヘルプに反映する
        public void UpdateOutputDepthToolTip()
        {
            RaisePropertyChanged("OutputDepthToolTip");
        }

        public bool EnableDeinterlace
        {
            get { return Data.EnableDeinterlace; }
            set
            {
                if (Data.EnableDeinterlace == value) return;
                Data.EnableDeinterlace = value;
                RaisePropertyChanged();
            }
        }

        public int DeinterlaceAlgorithm
        {
            get { return (int)Data.DeinterlaceAlgorithm; }
            set
            {
                if (Data.DeinterlaceAlgorithm == (EncoderFilterDeinterlace)value) return;
                Data.DeinterlaceAlgorithm = (EncoderFilterDeinterlace)value;
                RaisePropertyChanged();
                RaisePropertyChanged("AfsPresetVisible");
                RaisePropertyChanged("AfsPresetIndex");
                RaisePropertyChanged("KfmModeVisible");
                RaisePropertyChanged("KfmModeIndex");
                RaisePropertyChanged("KfmEnableUcf");
                RaisePropertyChanged("DeintModeVisible");
                RaisePropertyChanged("DeintModeIndex");
                RaisePropertyChanged("DeinterlaceAlgorithmToolTip");
                RaisePropertyChanged("DeinterlaceParamToolTip");
            }
        }

        public bool AfsPresetVisible
        {
            get { return Data.DeinterlaceAlgorithm == EncoderFilterDeinterlace.Afs; }
        }

        public int AfsPresetIndex
        {
            get { return (int)Data.AfsPreset; }
            set
            {
                if (value < 0 || value >= AfsPresetList.Length) return;
                if (Data.AfsPreset == (EncoderFilterAfsPreset)value) return;
                Data.AfsPreset = (EncoderFilterAfsPreset)value;
                RaisePropertyChanged();
            }
        }

        public bool KfmModeVisible
        {
            get { return Data.DeinterlaceAlgorithm == EncoderFilterDeinterlace.KFM; }
        }

        public int KfmModeIndex
        {
            get { return (int)Data.KfmMode; }
            set
            {
                if (value < 0 || value >= KfmModeList.Length) return;
                if (Data.KfmMode == (EncoderFilterKfmMode)value) return;
                Data.KfmMode = (EncoderFilterKfmMode)value;
                RaisePropertyChanged();
            }
        }

        // vpp-kfm の ucf。既定は off
        public bool KfmEnableUcf
        {
            get { return Data.KfmEnableUcf; }
            set
            {
                if (Data.KfmEnableUcf == value) return;
                Data.KfmEnableUcf = value;
                RaisePropertyChanged();
            }
        }

        public string KfmUcfToolTip { get { return EncoderFilterHelp.KfmUcf; } }

        // nnedi/yadif/bwdifは選択肢が同じnormal/bobなので1つのComboBoxを共用する
        public bool DeintModeVisible
        {
            get
            {
                return Data.DeinterlaceAlgorithm == EncoderFilterDeinterlace.NNEDI ||
                    Data.DeinterlaceAlgorithm == EncoderFilterDeinterlace.Yadif ||
                    Data.DeinterlaceAlgorithm == EncoderFilterDeinterlace.Bwdif;
            }
        }

        public int DeintModeIndex
        {
            get
            {
                switch (Data.DeinterlaceAlgorithm)
                {
                    case EncoderFilterDeinterlace.NNEDI: return (int)Data.NnediMode;
                    case EncoderFilterDeinterlace.Yadif: return (int)Data.YadifMode;
                    case EncoderFilterDeinterlace.Bwdif: return (int)Data.BwdifMode;
                    default: return 0;
                }
            }
            set
            {
                if (value < 0 || value >= DeintModeList.Length) return;
                switch (Data.DeinterlaceAlgorithm)
                {
                    case EncoderFilterDeinterlace.NNEDI:
                        if (Data.NnediMode == (EncoderFilterDeintMode)value) return;
                        Data.NnediMode = (EncoderFilterDeintMode)value;
                        break;
                    case EncoderFilterDeinterlace.Yadif:
                        if (Data.YadifMode == (EncoderFilterDeintMode)value) return;
                        Data.YadifMode = (EncoderFilterDeintMode)value;
                        break;
                    case EncoderFilterDeinterlace.Bwdif:
                        if (Data.BwdifMode == (EncoderFilterDeintMode)value) return;
                        Data.BwdifMode = (EncoderFilterDeintMode)value;
                        break;
                    default:
                        return;
                }
                RaisePropertyChanged();
            }
        }

        public bool EnableDenoise
        {
            get { return Data.EnableDenoise; }
            set
            {
                if (Data.EnableDenoise == value) return;
                Data.EnableDenoise = value;
                RaisePropertyChanged();
            }
        }

        public int DenoiseAlgorithm
        {
            get { return (int)Data.DenoiseAlgorithm; }
            set
            {
                if (Data.DenoiseAlgorithm == (EncoderFilterDenoise)value) return;
                Data.DenoiseAlgorithm = (EncoderFilterDenoise)value;
                RaisePropertyChanged();
                RaisePropertyChanged("DenoiseValue");
                RaisePropertyChanged("DenoiseValueLabel");
                RaisePropertyChanged("DenoiseValueVisible");
                RaisePropertyChanged("DenoiseAlgorithmToolTip");
                RaisePropertyChanged("DenoiseValueToolTip");
            }
        }

        public double DenoiseValue
        {
            get
            {
                switch (Data.DenoiseAlgorithm)
                {
                    case EncoderFilterDenoise.KNN: return Data.KnnStrength;
                    case EncoderFilterDenoise.NLMeans: return Data.NlmeansSigma;
                    case EncoderFilterDenoise.PMD: return Data.PmdStrength;
                    case EncoderFilterDenoise.DenoiseDct: return Data.DenoiseDctSigma;
                    case EncoderFilterDenoise.Smooth: return Data.SmoothQP;
                    case EncoderFilterDenoise.FFT3D: return Data.Fft3dSigma;
                    case EncoderFilterDenoise.Convolution3D: return Data.Convolution3dThresh;
                    case EncoderFilterDenoise.MSmooth: return Data.MsmoothStrength;
                    default: return 0;
                }
            }
            set
            {
                switch (Data.DenoiseAlgorithm)
                {
                    case EncoderFilterDenoise.KNN: if (Data.KnnStrength == value) return; Data.KnnStrength = value; break;
                    case EncoderFilterDenoise.NLMeans: if (Data.NlmeansSigma == value) return; Data.NlmeansSigma = value; break;
                    case EncoderFilterDenoise.PMD: if (Data.PmdStrength == value) return; Data.PmdStrength = value; break;
                    case EncoderFilterDenoise.DenoiseDct: if (Data.DenoiseDctSigma == value) return; Data.DenoiseDctSigma = value; break;
                    case EncoderFilterDenoise.Smooth:
                        int smooth = (int)Math.Round(value);
                        if (Data.SmoothQP == smooth) return;
                        Data.SmoothQP = smooth;
                        break;
                    case EncoderFilterDenoise.FFT3D: if (Data.Fft3dSigma == value) return; Data.Fft3dSigma = value; break;
                    case EncoderFilterDenoise.Convolution3D: if (Data.Convolution3dThresh == value) return; Data.Convolution3dThresh = value; break;
                    case EncoderFilterDenoise.MSmooth:
                        int msmooth = (int)Math.Round(value);
                        if (Data.MsmoothStrength == msmooth) return;
                        Data.MsmoothStrength = msmooth;
                        break;
                    default: return;
                }
                RaisePropertyChanged();
            }
        }

        public string DenoiseValueLabel
        {
            get
            {
                switch (Data.DenoiseAlgorithm)
                {
                    case EncoderFilterDenoise.KNN: return "強さ (0.0 - 1.0)";
                    case EncoderFilterDenoise.NLMeans: return "強さ (0.0以上)";
                    case EncoderFilterDenoise.PMD: return "強さ (0 - 100)";
                    case EncoderFilterDenoise.DenoiseDct: return "σ (0.0以上)";
                    case EncoderFilterDenoise.Smooth: return "qp (1 - 63)";
                    case EncoderFilterDenoise.FFT3D: return "強度 (0.0 - 100.0)";
                    case EncoderFilterDenoise.Convolution3D: return "強度 (0.0 - 255.0)";
                    case EncoderFilterDenoise.MSmooth: return "強さ (0 - 20)";
                    default: return "";
                }
            }
        }

        public bool DenoiseValueVisible { get { return Data.DenoiseAlgorithm != EncoderFilterDenoise.HQDN3D; } }

        public bool EnableResize
        {
            get { return Data.EnableResize; }
            set { if (Data.EnableResize == value) return; Data.EnableResize = value; RaisePropertyChanged(); }
        }

        public int ResizeWidth
        {
            get { return Data.ResizeWidth; }
            set { if (Data.ResizeWidth == value) return; Data.ResizeWidth = value; RaisePropertyChanged(); }
        }

        public int ResizeHeight
        {
            get { return Data.ResizeHeight; }
            set { if (Data.ResizeHeight == value) return; Data.ResizeHeight = value; RaisePropertyChanged(); }
        }

        public bool EnableEdgeEnhance
        {
            get { return Data.EnableEdgeEnhance; }
            set { if (Data.EnableEdgeEnhance == value) return; Data.EnableEdgeEnhance = value; RaisePropertyChanged(); }
        }

        public int EdgeAlgorithm
        {
            get { return (int)Data.EdgeAlgorithm; }
            set
            {
                if (Data.EdgeAlgorithm == (EncoderFilterEdge)value) return;
                Data.EdgeAlgorithm = (EncoderFilterEdge)value;
                RaisePropertyChanged();
                RaisePropertyChanged("EdgeValue");
                RaisePropertyChanged("EdgeValueLabel");
                RaisePropertyChanged("EdgeAlgorithmToolTip");
            }
        }

        public double EdgeValue
        {
            get
            {
                switch (Data.EdgeAlgorithm)
                {
                    case EncoderFilterEdge.EdgeLevel: return Data.EdgeLevelStrength;
                    case EncoderFilterEdge.WarpSharp: return Data.WarpSharpDepth;
                    case EncoderFilterEdge.MSharpen: return Data.MSharpenStrength;
                    default: return Data.UnsharpWeight;
                }
            }
            set
            {
                switch (Data.EdgeAlgorithm)
                {
                    case EncoderFilterEdge.EdgeLevel: if (Data.EdgeLevelStrength == value) return; Data.EdgeLevelStrength = value; break;
                    case EncoderFilterEdge.WarpSharp: if (Data.WarpSharpDepth == value) return; Data.WarpSharpDepth = value; break;
                    case EncoderFilterEdge.MSharpen: if (Data.MSharpenStrength == value) return; Data.MSharpenStrength = value; break;
                    default: if (Data.UnsharpWeight == value) return; Data.UnsharpWeight = value; break;
                }
                RaisePropertyChanged();
            }
        }

        public string EdgeValueLabel
        {
            get
            {
                switch (Data.EdgeAlgorithm)
                {
                    case EncoderFilterEdge.EdgeLevel: return "特性 (-31 - 31)";
                    case EncoderFilterEdge.WarpSharp: return "深度 (-128 - 128)";
                    case EncoderFilterEdge.MSharpen: return "深度 (0.0 - 1.0)";
                    default: return "強さ (0 - 10)";
                }
            }
        }

        public bool EnableDeband
        {
            get { return Data.EnableDeband; }
            set { if (Data.EnableDeband == value) return; Data.EnableDeband = value; RaisePropertyChanged(); }
        }

        public bool EnableOutputDepth
        {
            get { return Data.EnableOutputDepth; }
            set { if (Data.EnableOutputDepth == value) return; Data.EnableOutputDepth = value; RaisePropertyChanged(); }
        }

        public int OutputDepth
        {
            get { return (int)Data.OutputDepth; }
            set
            {
                if (Data.OutputDepth == (EncoderFilterOutputDepth)value) return;
                Data.OutputDepth = (EncoderFilterOutputDepth)value;
                RaisePropertyChanged();
            }
        }
    }

    public class DisplayEncoderFilter : ViewModel
    {
        public string Name
        {
            get
            {
                switch (EncoderType)
                {
                    case EncoderType.QSVEnc: return "QSVEncフィルタの設定";
                    case EncoderType.NVEnc: return "NVEncフィルタの設定";
                    case EncoderType.VCEEnc: return "VCEEncフィルタの設定";
                    default: return "エンコーダフィルタの設定";
                }
            }
        }

        public ProfileSetting Data { get; private set; }

        public EncoderType EncoderType { get; private set; }

        public DisplayEncoderFilterSetting EncoderFilterSetting { get; private set; }

        public DisplayEncoderFilter(ProfileSetting data, EncoderType encoderType,
            DisplayEncoderFilterSetting encoderFilterSetting)
        {
            Data = data;
            EncoderType = encoderType;
            EncoderFilterSetting = encoderFilterSetting;
        }

        // 追加コマンド欄のポップアップヘルプ（文言はEncoderFilterHelpでWebUIと共有）
        public string FilterOptionToolTip { get { return EncoderFilterHelp.FilterOption; } }

        public string FilterOption
        {
            get
            {
                switch (EncoderType)
                {
                    case EncoderType.QSVEnc: return Data.QSVEncFilterOption;
                    case EncoderType.NVEnc: return Data.NVEncFilterOption;
                    case EncoderType.VCEEnc: return Data.VCEEncFilterOption;
                    default: return null;
                }
            }
            set
            {
                switch (EncoderType)
                {
                    case EncoderType.QSVEnc:
                        if (Data.QSVEncFilterOption == value) return;
                        Data.QSVEncFilterOption = value;
                        break;
                    case EncoderType.NVEnc:
                        if (Data.NVEncFilterOption == value) return;
                        Data.NVEncFilterOption = value;
                        break;
                    case EncoderType.VCEEnc:
                        if (Data.VCEEncFilterOption == value) return;
                        Data.VCEEncFilterOption = value;
                        break;
                    default:
                        return;
                }
                RaisePropertyChanged();
            }
        }
    }

    public class DisplayProfile : ViewModel
    {
        private byte[] appliedProfile;
        public ProfileSetting Data { get; private set; }

        private byte[] SerializeProfile()
        {
            using var stream = new MemoryStream();
            new DataContractSerializer(typeof(ProfileSetting)).WriteObject(stream, Data);
            return stream.ToArray();
        }

        // 通知を出さない入れ子の設定も含めて、サーバー通知を受けた時点の内容を保存する。
        internal void RememberAppliedProfile() => appliedProfile = SerializeProfile();

        internal bool HasUnappliedChanges() => appliedProfile == null || !appliedProfile.AsSpan().SequenceEqual(SerializeProfile());

        public DisplayFilterSetting Filter { get; private set; }

        public DisplayCustomFilter CustomFilter { get; private set; }

        public DisplayEncoderFilterSetting EncoderFilterSetting { get; private set; }

        public ClientModel Model { get; private set; }

        public DisplayResource[] Resources { get; private set; }

        public ViewModel[] FilterOptions { get; private set; }

        public DisplayProfile(ProfileSetting data, ClientModel model, DisplayResource[] resources)
        {
            Data = data;
            Filter = new DisplayFilterSetting(data.FilterSetting, model);
            CustomFilter = new DisplayCustomFilter() { Model = model, Data = data };
            EncoderFilterSetting = new DisplayEncoderFilterSetting(data);
            Model = model;
            Resources = resources;

            FilterOptions = new ViewModel[]
            {
                new DisplayNoFilter(),
                Filter,
                CustomFilter,
                new DisplayEncoderFilter(data, EncoderType.QSVEnc, EncoderFilterSetting),
                new DisplayEncoderFilter(data, EncoderType.NVEnc, EncoderFilterSetting),
                new DisplayEncoderFilter(data, EncoderType.VCEEnc, EncoderFilterSetting)
            };

            CompositeDisposable.Add(new PropertyChangedEventListener(
                Model, ModelPropertyChanged));
            CompositeDisposable.Add(new PropertyChangedEventListener(
                Resources[(int)ResourcePhase.Encode], EncodeResourcePropertyChanged));
        }

        private void ModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Setting")
            {
                UpdateWarningText();
            }
        }

        private void EncodeResourcePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            UpdateWarningText();
        }

        #region Name変更通知プロパティ
        public string Name {
            get { return Data.Name; }
            set { 
                if (Data.Name == value)
                    return;
                Data.Name = value;
                RaisePropertyChanged();
                RaisePropertyChanged("SortKey");
            }
        }
        public string SortKey {
            get {
                if (Data.Name.StartsWith("サンプル_")) return Data.Name;
                return "_" + Data.Name;
            }
        }
        #endregion

        #region FilterOption変更通知プロパティ
        public int FilterOption
        {
            get { return (int)Data.FilterOption; }
            set
            {
                if (Data.FilterOption == (FilterOption)value)
                    return;
                Data.FilterOption = (FilterOption)value;
                UpdateBitrate();
                RaisePropertyChanged();
                RaisePropertyChanged("SelectedFilterOption");
            }
        }
        public ViewModel SelectedFilterOption
        {
            get
            {
                return FilterOptions[(int)Data.FilterOption];
            }
        }
        #endregion

        #region EncoderTypeInt変更通知プロパティ
        public int EncoderTypeInt {
            get { return (int)Data.EncoderType; }
            set {
                if ((int)Data.EncoderType == value)
                    return;
                Data.EncoderType = (EncoderType)value;
                UpdateWarningText();
                RaisePropertyChanged();
                RaisePropertyChanged("EncoderOption");
                RaisePropertyChanged("CMQualityOffsetEnabled");
                RaisePropertyChanged("ForceSAREnabled");
                UpdateMpeg2PartialAvailability();
                EncoderFilterSetting.UpdateOutputDepthToolTip();
            }
        }
        #endregion

        #region EncoderOption変更通知プロパティ
        public string EncoderOption {
            get {
                switch (Data.EncoderType)
                {
                    case EncoderType.x264: return Data.X264Option;
                    case EncoderType.x265: return Data.X265Option;
                    case EncoderType.QSVEnc: return Data.QSVEncOption;
                    case EncoderType.NVEnc: return Data.NVEncOption;
                    case EncoderType.VCEEnc: return Data.VCEEncOption;
                    case EncoderType.SVTAV1: return Data.SVTAV1Option;
                    case EncoderType.x262: return Data.X262Option;
                }
                return null;
            }
            set {
                switch (Data.EncoderType)
                {
                    case EncoderType.x264:
                        if (Data.X264Option == value)
                            return;
                        Data.X264Option = value;
                        break;
                    case EncoderType.x265:
                        if (Data.X265Option == value)
                            return;
                        Data.X265Option = value;
                        break;
                    case EncoderType.QSVEnc:
                        if (Data.QSVEncOption == value)
                            return;
                        Data.QSVEncOption = value;
                        break;
                    case EncoderType.NVEnc:
                        if (Data.NVEncOption == value)
                            return;
                        Data.NVEncOption = value;
                        break;
                    case EncoderType.VCEEnc:
                        if (Data.VCEEncOption == value)
                            return;
                        Data.VCEEncOption = value;
                        break;
                    case EncoderType.SVTAV1:
                        if (Data.SVTAV1Option == value)
                            return;
                        Data.SVTAV1Option = value;
                        break;
                    case EncoderType.x262:
                        if (Data.X262Option == value)
                            return;
                        Data.X262Option = value;
                        break;
                    default:
                        return;
                }
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion
        public bool ForceSAREnabled { get { return Data.EncoderType == EncoderType.SVTAV1; } }

        #region ForceSAR変更通知プロパティ
        public bool ForceSAR
        {
            get { return Data.ForceSAR; }
            set
            {
                if (Data.ForceSAR == value)
                    return;
                Data.ForceSAR = value;
                RaisePropertyChanged();
            }
        }
        #endregion


        #region ForceSARWidth変更通知プロパティ
        public int ForceSARWidth
        {
            get { return Data.ForceSARWidth; }
            set
            {
                if (Data.ForceSARWidth == value)
                    return;
                Data.ForceSARWidth = value;
                RaisePropertyChanged();
            }
        }
        #endregion


        #region ForceSARHeight変更通知プロパティ
        public int ForceSARHeight
        {
            get { return Data.ForceSARHeight; }
            set
            {
                if (Data.ForceSARHeight == value)
                    return;
                Data.ForceSARHeight = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AutoBuffer変更通知プロパティ
        public bool AutoBuffer {
            get { return Data.AutoBuffer; }
            set {
                if (Data.AutoBuffer == value)
                    return;
                Data.AutoBuffer = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TwoPass変更通知プロパティ
        public bool TwoPass {
            get { return Data.TwoPass; }
            set {
                if (Data.TwoPass == value)
                    return;
                Data.TwoPass = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EncoderParallel変更通知プロパティ
        public int EncoderParallel
        {
            get { return Data.EncoderParallel; }
            set
            {
                if (Data.EncoderParallel == value)
                    return;
                Data.EncoderParallel = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MinOutputDuration変更通知プロパティ
        public bool EnableMinOutputDuration
        {
            get { return Data.MinOutputDuration > 0; }
            set
            {
                var enabled = Data.MinOutputDuration > 0;
                if (enabled == value)
                    return;
                Data.MinOutputDuration = value ? 5 : 0;
                RaisePropertyChanged();
                RaisePropertyChanged("MinOutputDuration");
                RaisePropertyChanged("MinOutputDurationInput");
            }
        }

        public int MinOutputDurationInput
        {
            get { return Data.MinOutputDuration > 0 ? Data.MinOutputDuration : 5; }
            set
            {
                MinOutputDuration = Math.Max(1, value);
            }
        }

        public int MinOutputDuration
        {
            get { return Data.MinOutputDuration; }
            set
            {
                if (Data.MinOutputDuration == value)
                    return;
                var enabled = Data.MinOutputDuration > 0;
                Data.MinOutputDuration = value;
                if (enabled != (Data.MinOutputDuration > 0))
                {
                    RaisePropertyChanged("EnableMinOutputDuration");
                }
                RaisePropertyChanged("MinOutputDurationInput");
                RaisePropertyChanged();
            }
        }
        #endregion

        #region CMカット点オフセット変更通知プロパティ
        public bool CmCutOffsetAvailable
        {
            get { return Data.OutputMask == 2 || Data.OutputMask == 8; }
        }

        public bool EnableCmCutOffset
        {
            get { return CmCutOffsetAvailable && Data.CmCutOffsetFrames > 0; }
            set { CmCutOffsetFrames = value && CmCutOffsetAvailable ? CmCutOffsetFramesInput : 0; }
        }

        public int CmCutOffsetFramesInput
        {
            get { return Data.CmCutOffsetFrames > 0 ? Data.CmCutOffsetFrames : 1; }
            set { CmCutOffsetFrames = value; }
        }

        public int CmCutOffsetFrames
        {
            get { return Data.CmCutOffsetFrames; }
            set
            {
                value = CmCutOffsetAvailable ? Math.Max(0, value) : 0;
                if (Data.CmCutOffsetFrames == value)
                    return;
                Data.CmCutOffsetFrames = value;
                RaisePropertyChanged();
                RaisePropertyChanged("EnableCmCutOffset");
                RaisePropertyChanged("CmCutOffsetFramesInput");
            }
        }

        private void UpdateCmCutOffsetAvailability()
        {
            if (!CmCutOffsetAvailable)
            {
                CmCutOffsetFrames = 0;
            }
            RaisePropertyChanged("CmCutOffsetAvailable");
            RaisePropertyChanged("EnableCmCutOffset");
        }
        #endregion

        #region Mpeg2Partial変更通知プロパティ
        public bool Mpeg2Partial
        {
            get { return Data.Mpeg2Partial; }
            set
            {
                if (value && !Mpeg2PartialVisible)
                {
                    value = false;
                }
                if (Data.Mpeg2Partial == value)
                {
                    if (value)
                    {
                        ApplyMpeg2PartialConstraints();
                    }
                    return;
                }
                Data.Mpeg2Partial = value;
                if (value)
                {
                    ApplyMpeg2PartialConstraints();
                }
                RaisePropertyChanged();
                RaisePropertyChanged("Mpeg2PartialConstraintsEnabled");
            }
        }

        public bool Mpeg2PartialVisible
        {
            get
            {
                return Data.EncoderType == EncoderType.x262
                    && ProfileSettingExtensions.Mpeg2PartialOutputMasks.Contains(Data.OutputMask);
            }
        }

        public bool Mpeg2PartialConstraintsEnabled
        {
            get { return !Data.Mpeg2Partial; }
        }

        private void ApplyMpeg2PartialConstraints()
        {
            EncoderOption = "";
            FilterOption = (int)global::Amatsukaze.Server.FilterOption.None;
            EnableAudioEncode = false;
            NoDelogo = true;
            TwoPass = false;
            DisableChapter = false;
            TsreplaceRemoveTypeD = true;
        }

        private void UpdateMpeg2PartialAvailability()
        {
            RaisePropertyChanged("Mpeg2PartialVisible");
            if (!Mpeg2PartialVisible)
            {
                Mpeg2Partial = false;
            }
        }
        #endregion

        #region MuxerAddEncoderCmd変更通知プロパティ
        public bool MuxerAddEncoderCmd
        {
            get { return Data.MuxerAddEncoderCmd; }
            set
            {
                if (Data.MuxerAddEncoderCmd == value)
                    return;
                Data.MuxerAddEncoderCmd = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SARInContainerOnly変更通知プロパティ
        public bool SARInContainerOnly
        {
            get { return Data.SARInContainerOnly; }
            set
            {
                if (Data.SARInContainerOnly == value)
                    return;
                Data.SARInContainerOnly = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SplitSub変更通知プロパティ
        public bool SplitSub {
            get { return Data.SplitSub; }
            set {
                if (Data.SplitSub == value)
                    return;
                Data.SplitSub = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region OutputMask変更通知プロパティ
        public DisplayOutputMask OutputMask {
            get {
                return
                  OutputOptionList_.FirstOrDefault(s => s.Mask == Data.OutputMask)
                  ?? OutputOptionList_[0];
            }
            set {
                if (Data.OutputMask == value?.Mask)
                    return;
                Data.OutputMask = value?.Mask ?? OutputOptionList_[0].Mask;
                UpdateCmCutOffsetAvailability();
                UpdateWarningText();
                RaisePropertyChanged();
                RaisePropertyChanged("CMQualityOffsetEnabled");
                UpdateMpeg2PartialAvailability();
            }
        }
        #endregion

        #region BitrateA変更通知プロパティ
        public double BitrateA {
            get { return Data.Bitrate.A; }
            set {
                if (Data.Bitrate.A == value)
                    return;
                Data.Bitrate.A = value;
                UpdateBitrate();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region BitrateB変更通知プロパティ
        public double BitrateB {
            get { return Data.Bitrate.B; }
            set {
                if (Data.Bitrate.B == value)
                    return;
                Data.Bitrate.B = value;
                UpdateBitrate();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region BitrateH264変更通知プロパティ
        public double BitrateH264 {
            get { return Data.Bitrate.H264; }
            set {
                if (Data.Bitrate.H264 == value)
                    return;
                Data.Bitrate.H264 = value;
                UpdateBitrate();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region BitrateCM変更通知プロパティ
        public double BitrateCM {
            get { return Data.BitrateCM; }
            set {
                if (Data.BitrateCM == value)
                    return;
                Data.BitrateCM = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region CMQualityOffset変更通知プロパティ
        public double CMQualityOffset
        {
            get { return Data.CMQualityOffset; }
            set
            {
                if (Data.CMQualityOffset == value)
                    return;
                Data.CMQualityOffset = value;
                RaisePropertyChanged();
            }
        }
        #endregion
        public bool CMQualityOffsetEnabled { get {
                if (Data.EncoderType == EncoderType.QSVEnc || Data.EncoderType == EncoderType.NVEnc)
                {
                    return true;
                }
                if ((Data.EncoderType == EncoderType.x264 || Data.EncoderType == EncoderType.x262 || Data.EncoderType == EncoderType.x265 || Data.EncoderType == EncoderType.SVTAV1)
                    && Data.OutputMask == 6 /*本編とCMを分離*/)
                {
                    return true;
                }
                return false;
            } }

        #region JLSCommandFile変更通知プロパティ
        public object JLSCommandFile {
            get {
                return (object)Data.JLSCommandFile ?? NullValue.Value;
            }
            set {
                if (value == null) return; // なぜかnullがセットされることがあるので
                var newValue = (value is NullValue) ? null : (value as string);
                if (Data.JLSCommandFile == newValue)
                    return;
                Data.JLSCommandFile = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region JLSOption変更通知プロパティ
        public string JLSOption {
            get { return Data.JLSOption; }
            set {
                if (Data.JLSOption == value)
                    return;
                Data.JLSOption = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ChapterExeOptions変更通知プロパティ
        public string ChapterExeOptions
        {
            get { return Data.ChapterExeOption; }
            set
            {
                if (Data.ChapterExeOption == value)
                    return;
                Data.ChapterExeOption = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableJLSOption変更通知プロパティ
        public bool EnableJLSOption {
            get { return Data.EnableJLSOption; }
            set {
                if (Data.EnableJLSOption == value)
                    return;
                Data.EnableJLSOption = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DisableChapter変更通知プロパティ
        public bool DisableChapter {
            get { return Data.DisableChapter; }
            set {
                if (Data.DisableChapter == value)
                    return;
                Data.DisableChapter = value;
                // チャプター・CM解析を無効にする場合は、チャプター別ファイル出力も無効にする
                if (value)
                {
                    OutputChapter = false;
                }
                RaisePropertyChanged();
            }
        }
        #endregion

        #region OutputChapter変更通知プロパティ
        public bool OutputChapter {
            get { return Data.OutputChapter; }
            set {
                if (Data.OutputChapter == value)
                    return;
                Data.OutputChapter = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DisableSubs変更通知プロパティ
        public bool DisableSubs {
            get { return Data.DisableSubs; }
            set {
                if (Data.DisableSubs == value)
                    return;
                Data.DisableSubs = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DisablePgsSub変更通知プロパティ
        public bool DisablePgsSub {
            get { return Data.DisablePgsSub; }
            set {
                if (Data.DisablePgsSub == value)
                    return;
                Data.DisablePgsSub = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PgsFontFamily変更通知プロパティ
        public string PgsFontFamily {
            get { return Data.PgsFontFamily; }
            set {
                if (Data.PgsFontFamily == value)
                    return;
                Data.PgsFontFamily = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableWebVTT変更通知プロパティ
        public bool EnableWebVTT {
            get { return Data.EnableWebVTT; }
            set {
                if (Data.EnableWebVTT == value)
                    return;
                Data.EnableWebVTT = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SubMode変更通知プロパティ
        public int SubMode {
            get { return (int)Data.SubMode; }
            set {
                if ((int)Data.SubMode == value)
                    return;
                Data.SubMode = (Amatsukaze.Server.SubtitleMode)value;
                RaisePropertyChanged();
                RaisePropertyChanged("IsWhisperMode");
            }
        }
        public bool IsWhisperMode { get { return Data.SubMode != Amatsukaze.Server.SubtitleMode.Arib; } }
        #endregion

        #region WhisperModel変更通知プロパティ
        public int WhisperModel {
            get { return (int)Data.WhisperModel; }
            set {
                if ((int)Data.WhisperModel == value)
                    return;
                Data.WhisperModel = (Amatsukaze.Server.WhisperModelType)value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region WhisperOption変更通知プロパティ
        public string WhisperOption {
            get { return Data.WhisperOption; }
            set {
                if (Data.WhisperOption == value)
                    return;
                Data.WhisperOption = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region WhisperParallel変更通知プロパティ
        public bool WhisperParallel {
            get { return Data.WhisperParallel; }
            set {
                if (Data.WhisperParallel == value)
                    return;
                Data.WhisperParallel = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IgnoreNoDrcsMap変更通知プロパティ
        public bool IgnoreNoDrcsMap {
            get { return Data.IgnoreNoDrcsMap; }
            set {
                if (Data.IgnoreNoDrcsMap == value)
                    return;
                Data.IgnoreNoDrcsMap = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableNicoJK変更通知プロパティ
        public bool EnableNicoJK {
            get { return Data.EnableNicoJK; }
            set {
                if (Data.EnableNicoJK == value)
                    return;
                Data.EnableNicoJK = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NicoJKReferenceMode変更通知プロパティ
        public int NicoJKReferenceMode {
            get { return Data.NicoJKReferenceMode; }
            set {
                if (Data.NicoJKReferenceMode == value)
                    return;
                Data.NicoJKReferenceMode = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IgnoreNicoJKError変更通知プロパティ
        public bool IgnoreNicoJKError {
            get { return Data.IgnoreNicoJKError; }
            set {
                if (Data.IgnoreNicoJKError == value)
                    return;
                Data.IgnoreNicoJKError = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NicoJKLog変更通知プロパティ
        public bool NicoJKLog {
            get { return Data.NicoJKLog; }
            set {
                if (Data.NicoJKLog == value)
                    return;
                Data.NicoJKLog = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NicoJKFormat720S変更通知プロパティ
        public bool NicoJKFormat720S {
            get { return Data.NicoJKFormats[0]; }
            set {
                if (Data.NicoJKFormats[0] == value)
                    return;
                Data.NicoJKFormats[0] = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NicoJKFormat720T変更通知プロパティ
        public bool NicoJKFormat720T {
            get { return Data.NicoJKFormats[1]; }
            set {
                if (Data.NicoJKFormats[1] == value)
                    return;
                Data.NicoJKFormats[1] = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NicoJKFormat1080S変更通知プロパティ
        public bool NicoJKFormat1080S {
            get { return Data.NicoJKFormats[2]; }
            set {
                if (Data.NicoJKFormats[2] == value)
                    return;
                Data.NicoJKFormats[2] = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NicoJKFormat1080T変更通知プロパティ
        public bool NicoJKFormat1080T {
            get { return Data.NicoJKFormats[3]; }
            set {
                if (Data.NicoJKFormats[3] == value)
                    return;
                Data.NicoJKFormats[3] = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region LooseLogoDetection変更通知プロパティ
        public bool LooseLogoDetection {
            get { return Data.LooseLogoDetection; }
            set {
                if (Data.LooseLogoDetection == value)
                    return;
                Data.LooseLogoDetection = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IgnoreNoLogo変更通知プロパティ
        public bool IgnoreNoLogo {
            get { return Data.IgnoreNoLogo; }
            set {
                if (Data.IgnoreNoLogo == value)
                    return;
                Data.IgnoreNoLogo = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NoLogoInCM変更通知プロパティ
        public bool NoLogoInCM {
            get { return Data.NoLogoInCM; }
            set {
                if (Data.NoLogoInCM == value)
                    return;
                Data.NoLogoInCM = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NoDelogo変更通知プロパティ
        public bool NoDelogo {
            get { return Data.NoDelogo; }
            set {
                if (Data.NoDelogo == value)
                    return;
                Data.NoDelogo = value;
                RaisePropertyChanged();
            }
        }
        #endregion


        #region ParallelLogoAnalysis変更通知プロパティ
        public bool ParallelLogoAnalysis
        {
            get { return Data.ParallelLogoAnalysis; }
            set
            {
                if (Data.ParallelLogoAnalysis == value)
                    return;
                Data.ParallelLogoAnalysis = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MoveInputFile変更通知プロパティ
        public bool MoveInputFile {
            get {
                bool MoveInputFile = !Data.DisableMoveInputFile;
                return MoveInputFile; 
            }
            set {
                bool DisableMoveInputFile = !value;
                if (Data.DisableMoveInputFile == DisableMoveInputFile)
                    return;
                if (DisableMoveInputFile) {
                    MoveEDCBFiles = false;
                }
                Data.DisableMoveInputFile = DisableMoveInputFile;
                RaisePropertyChanged();
                // MoveInputFileが変更されたときにMoveEDCBFilesの変更も通知
                RaisePropertyChanged("MoveEDCBFiles");
            }
        }
        #endregion

        #region MoveEDCBFiles変更通知プロパティ
        public bool MoveEDCBFiles {
            get { 
                return Data.MoveEDCBFiles; 
            }
            set {
                if (Data.MoveEDCBFiles == value)
                    return;
                Data.MoveEDCBFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableRename変更通知プロパティ
        public bool EnableRename {
            get { return Data.EnableRename; }
            set {
                if (Data.EnableRename == value)
                    return;
                Data.EnableRename = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region RenameFormat変更通知プロパティ
        public string RenameFormat {
            get { return Data.RenameFormat; }
            set {
                if (Data.RenameFormat == value)
                    return;
                Data.RenameFormat = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableGunreFolder変更通知プロパティ
        public bool EnableGunreFolder {
            get { return Data.EnableGunreFolder; }
            set {
                if (Data.EnableGunreFolder == value)
                    return;
                Data.EnableGunreFolder = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SystemAviSynthPlugin変更通知プロパティ
        public bool SystemAviSynthPlugin {
            get { return Data.SystemAviSynthPlugin; }
            set {
                if (Data.SystemAviSynthPlugin == value)
                    return;
                Data.SystemAviSynthPlugin = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NoRemoveTmp変更通知プロパティ
        public bool NoRemoveTmp {
            get { return Data.NoRemoveTmp; }
            set {
                if (Data.NoRemoveTmp == value)
                    return;
                Data.NoRemoveTmp = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableAnalysisReuse変更通知プロパティ
        public bool EnableAnalysisReuse {
            get { return Data.EnableAnalysisReuse; }
            set {
                if (Data.EnableAnalysisReuse == value)
                    return;
                Data.EnableAnalysisReuse = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DisableLogFile変更通知プロパティ
        public bool DisableLogFile {
            get { return Data.DisableLogFile; }
            set {
                if (Data.DisableLogFile == value)
                    return;
                Data.DisableLogFile = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableCMLogFile変更通知プロパティ
        public bool EnableCMLogFile {
            get { return Data.EnableCMLogFile; }
            set {
                if (Data.EnableCMLogFile == value)
                    return;
                Data.EnableCMLogFile = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SaveProfileText変更通知プロパティ
        public bool SaveProfileText {
            get { return Data.SaveProfileText; }
            set {
                if (Data.SaveProfileText == value)
                    return;
                Data.SaveProfileText = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Mpeg2DecoderInt変更通知プロパティ
        public int Mpeg2DecoderInt {
            get { return (int)Data.Mpeg2Decoder; }
            set {
                if ((int)Data.Mpeg2Decoder == value)
                    return;
                Data.Mpeg2Decoder = (DecoderType)value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region H264DecoderInt変更通知プロパティ
        public int H264DecoderInt {
            get { return (int)Data.H264Deocder; }
            set {
                if ((int)Data.H264Deocder == value)
                    return;
                Data.H264Deocder = (DecoderType)value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region HEVCDecoderInt変更通知プロパティ
        public int HEVCDecoderInt
        {
            get { return (int)Data.HEVCDecoder; }
            set
            {
                if ((int)Data.HEVCDecoder == value)
                    return;
                Data.HEVCDecoder = (DecoderType)value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region OutputFormatInt変更通知プロパティ
        public int OutputFormatInt {
            get { return (int)Data.OutputFormat; }
            set {
                if ((int)Data.OutputFormat == value)
                    return;
                Data.OutputFormat = (FormatType)value;
                bool outputMaskChanged = false;
                if (Data.OutputFormat == FormatType.TSREPLACE)
                {
                    if (!TsreplaceOutputMasks.Contains(Data.OutputMask))
                    {
                        Data.OutputMask = TsreplaceOutputMasks[0];
                        outputMaskChanged = true;
                    }
                }
                UpdateWarningText();
                RaisePropertyChanged();
                RaisePropertyChanged("OutputOptionList");
                if (outputMaskChanged || Data.OutputFormat == FormatType.TSREPLACE)
                {
                    RaisePropertyChanged("OutputMask");
                }
                if (outputMaskChanged)
                {
                    UpdateCmCutOffsetAvailability();
                    UpdateMpeg2PartialAvailability();
                }
                RaisePropertyChanged("TsreplaceSelected");
            }
        }
        #endregion

        public bool TsreplaceSelected { get { return Data.OutputFormat == FormatType.TSREPLACE; } }

        #region UseMKVWhenSubExists変更通知プロパティ
        public bool UseMKVWhenSubExists
        {
            get { return Data.UseMKVWhenSubExists; }
            set
            {
                if (Data.UseMKVWhenSubExists == value)
                    return;
                Data.UseMKVWhenSubExists = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TsreplaceRemoveTypeD変更通知プロパティ
        public bool TsreplaceRemoveTypeD {
            get { return Data.TsreplaceRemoveTypeD; }
            set
            {
                if (Data.TsreplaceRemoveTypeD == value)
                    return;
                Data.TsreplaceRemoveTypeD = value;
                UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AddTsreplaceStartupPreroll変更通知プロパティ
        public bool AddTsreplaceStartupPreroll {
            get { return Data.AddTsreplaceStartupPreroll; }
            set {
                if (Data.AddTsreplaceStartupPreroll == value)
                    return;
                Data.AddTsreplaceStartupPreroll = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TsreplaceMuxTsTempFile変更通知プロパティ
        public bool TsreplaceMuxTsTempFile {
            get { return Data.TsreplaceMuxTsTempFile; }
            set {
                if (Data.TsreplaceMuxTsTempFile == value)
                    return;
                Data.TsreplaceMuxTsTempFile = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IgnoreEncodeAffinity変更通知プロパティ
        public bool IgnoreEncodeAffinity
        {
            get { return Data.IgnoreEncodeAffinity; }
            set
            {
                if (Data.IgnoreEncodeAffinity == value)
                    return;
                Data.IgnoreEncodeAffinity = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnablePmtCut変更通知プロパティ
        public bool EnablePmtCut {
            get { return Data.EnablePmtCut; }
            set { 
                if (Data.EnablePmtCut == value)
                    return;
                Data.EnablePmtCut = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PmtCutHeadRate変更通知プロパティ
        public double PmtCutHeadRate {
            get { return Data.PmtCutHeadRate; }
            set { 
                if (Data.PmtCutHeadRate == value)
                    return;
                Data.PmtCutHeadRate = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PmtCutTailRate変更通知プロパティ
        public double PmtCutTailRate {
            get { return Data.PmtCutTailRate; }
            set { 
                if (Data.PmtCutTailRate == value)
                    return;
                Data.PmtCutTailRate = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableMaxFadeLength変更通知プロパティ
        public bool EnableMaxFadeLength {
            get { return Data.EnableMaxFadeLength; }
            set { 
                if (Data.EnableMaxFadeLength == value)
                    return;
                Data.EnableMaxFadeLength = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MaxFadeLength変更通知プロパティ
        public int MaxFadeLength {
            get { return Data.MaxFadeLength; }
            set { 
                if (Data.MaxFadeLength == value)
                    return;
                Data.MaxFadeLength = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PreBatchFile変更通知プロパティ
        public string PreBatchFile {
            get { return string.IsNullOrEmpty(Data.PreBatchFile) ? "なし" : Data.PreBatchFile; }
            set {
                string val = (value == "なし") ? "" : value;
                if (Data.PreBatchFile == val)
                    return;
                Data.PreBatchFile = val;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PreEncodeBatchFile変更通知プロパティ
        public string PreEncodeBatchFile
        {
            get { return string.IsNullOrEmpty(Data.PreEncodeBatchFile) ? "なし" : Data.PreEncodeBatchFile; }
            set
            {
                string val = (value == "なし") ? "" : value;
                if (Data.PreEncodeBatchFile == val)
                    return;
                Data.PreEncodeBatchFile = val;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PostBatchFile変更通知プロパティ
        public string PostBatchFile {
            get { return string.IsNullOrEmpty(Data.PostBatchFile) ? "なし" : Data.PostBatchFile; }
            set {
                string val = (value == "なし") ? "" : value;
                if (Data.PostBatchFile == val)
                    return;
                Data.PostBatchFile = val;
                RaisePropertyChanged();
                // PostBatchFileが変更されたときにMoveInputFileとMoveEDCBFilesの変更も通知
                RaisePropertyChanged("MoveInputFile");
                RaisePropertyChanged("MoveEDCBFiles");
            }
        }
        #endregion

        #region NumEncodeBufferFrames変更通知プロパティ
        public int NumEncodeBufferFrames {
            get { return Data.NumEncodeBufferFrames; }
            set {
                if (Data.NumEncodeBufferFrames == value)
                    return;
                Data.NumEncodeBufferFrames = value;
                RaisePropertyChanged();
                RaisePropertyChanged("NumEncodeBufferFramesIndex");
            }
        }
        public int NumEncodeBufferFramesIndex {
            get {
                int index = (int)Math.Sqrt(Data.NumEncodeBufferFrames / 0.35 - 4);
                // 値が小さいところは誤差が大きくてずれるので調整
                if(Data.NumEncodeBufferFrames < 8)
                {
                    return index - 1;
                }
                return index;
            }
            set {
                int frames = (int)(0.35 * value * value + 4);
                if (Data.NumEncodeBufferFrames == frames)
                    return;
                Data.NumEncodeBufferFrames = frames;
                RaisePropertyChanged();
                RaisePropertyChanged("NumEncodeBufferFrames");
            }
        }
        #endregion

        #region AdditionalEraseLogo変更通知プロパティ
        public string AdditionalEraseLogo {
            get { return Data.AdditionalEraseLogo; }
            set { 
                if (Data.AdditionalEraseLogo == value)
                    return;
                Data.AdditionalEraseLogo = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableAudioEncode変更通知プロパティ
        public bool EnableAudioEncode {
            get { return Data.EnableAudioEncode; }
            set { 
                if (Data.EnableAudioEncode == value)
                    return;
                Data.EnableAudioEncode = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        public bool IgnoreVideoDisplayChanges {
            get { return Data.IgnoreVideoDisplayChanges; }
            set {
                if (Data.IgnoreVideoDisplayChanges == value)
                    return;
                Data.IgnoreVideoDisplayChanges = value;
                RaisePropertyChanged();
            }
        }

        #region AudioFormatChangeMode変更通知プロパティ
        public int AudioFormatChangeMode {
            get { return Server.ProfileSettingExtensions.NormalizeAudioFormatChangeMode(Data.AudioFormatChangeMode); }
            set {
                int mode = Server.ProfileSettingExtensions.NormalizeAudioFormatChangeMode(value);
                if (Data.AudioFormatChangeMode == mode)
                    return;
                Data.AudioFormatChangeMode = mode;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AudioEncoderType変更通知プロパティ
        public int AudioEncoderTypeInt {
            get { return (int)Data.AudioEncoderType; }
            set { 
                if ((int)Data.AudioEncoderType == value)
                    return;
                Data.AudioEncoderType = (AudioEncoderType)value;
                RaisePropertyChanged();
                RaisePropertyChanged("AudioEncoderOption");
            }
        }
        #endregion

        #region AudioEncoderOption変更通知プロパティ
        public string AudioEncoderOption {
            get {
                switch (Data.AudioEncoderType)
                {
                    case AudioEncoderType.NeroAac: return Data.NeroAacOption;
                    case AudioEncoderType.Qaac: return Data.QaacOption;
                    case AudioEncoderType.Fdkaac: return Data.FdkaacOption;
                    case AudioEncoderType.OpusEnc: return Data.OpusEncOption;
                }
                return null;
            }
            set {
                switch (Data.AudioEncoderType)
                {
                    case AudioEncoderType.NeroAac:
                        if (Data.NeroAacOption == value)
                            return;
                        Data.NeroAacOption = value;
                        break;
                    case AudioEncoderType.Qaac:
                        if (Data.QaacOption == value)
                            return;
                        Data.QaacOption = value;
                        break;
                    case AudioEncoderType.Fdkaac:
                        if (Data.FdkaacOption == value)
                            return;
                        Data.FdkaacOption = value;
                        break;
                    case AudioEncoderType.OpusEnc:
                        if (Data.OpusEncOption == value)
                            return;
                        Data.OpusEncOption = value;
                        break;
                    default:
                        return;
                }
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableAudioBitrate変更通知プロパティ
        public bool EnableAudioBitrate {
            get { return Data.EnableAudioBitrate; }
            set { 
                if (Data.EnableAudioBitrate == value)
                    return;
                Data.EnableAudioBitrate = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AudioBitrateInKbps変更通知プロパティ
        public int AudioBitrateInKbps {
            get { return Data.AudioBitrateInKbps; }
            set { 
                if (Data.AudioBitrateInKbps == value)
                    return;
                Data.AudioBitrateInKbps = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SettingWarningText変更通知プロパティ
        private string _SettingWarningText;

        public string SettingWarningText {
            get { return _SettingWarningText; }
            set {
                if (_SettingWarningText == value)
                    return;
                _SettingWarningText = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        public string[] EncoderList {
            get { return Server.ProfileSettingExtensions.EncoderList; }
        }
        public string[] Mpeg2DecoderList {
            get { return Server.ProfileSettingExtensions.Mpeg2DecoderList; }
        }
        public string[] H264DecoderList {
            get { return Server.ProfileSettingExtensions.H264DecoderList; }
        }
        public string[] HEVCDecoderList {
            get { return Server.ProfileSettingExtensions.HEVCDecoderList; }
        }

        // エンコード分割並列数 (1～8) 用のリスト
        public int[] EncoderParallelList {
            get { return new int[] { 1, 2, 3, 4, 5, 6, 7, 8 }; }
        }
        private static readonly int[] TsreplaceOutputMasks = ProfileSettingExtensions.TsreplaceOutputMasks;
        public DisplayOutputMask[] OutputOptionList_ = new DisplayOutputMask[]
        {
            new DisplayOutputMask()
            {
                Name = "通常", Mask = 1
            },
            new DisplayOutputMask()
            {
                Name = "CMをカット", Mask = 2
            },
            new DisplayOutputMask()
            {
                Name = "本編とCMを分離", Mask = 6
            },
            new DisplayOutputMask()
            {
                Name = "CMのみ", Mask = 4
            },
            new DisplayOutputMask()
            {
                Name = "前後のCMのみカット", Mask = 8
            }
        };
        public DisplayOutputMask[] OutputOptionList {
            get {
                if (Data.OutputFormat == FormatType.TSREPLACE) {
                    return OutputOptionList_.Where(opt => TsreplaceOutputMasks.Contains(opt.Mask)).ToArray();
                }
                return OutputOptionList_;
            }
        }
        public string[] FormatList {
            get { return Server.ProfileSettingExtensions.FormatList; }
        }

        public string[] SubtitleModeList {
            get { return Server.ProfileSettingExtensions.SubtitleModeList; }
        }
        public string[] WhisperModelList {
            get { return Server.ProfileSettingExtensions.WhisperModelList; }
        }
        public AudioFormatChangeModeItem[] AudioFormatChangeModeList { get; } =
            Server.ProfileSettingExtensions.AudioFormatChangeModeDisplayOrder.Select(mode => new AudioFormatChangeModeItem() {
                Value = mode,
                Name = Server.ProfileSettingExtensions.AudioFormatChangeModeList[mode]
            }).ToArray();
        public string AudioFormatChangeModeToolTip {
            get { return Server.ProfileSettingExtensions.AudioFormatChangeModeToolTip; }
        }
        public string[] AudioEncoderList {
            get { 
                if (Model?.Setting?.IsServerLinux ?? false) {
                    return new string[] { "----", "----", "fdkaac", "opusenc" };
                } else {
                    return Server.ProfileSettingExtensions.AudioEncoderList;
                }
            }

        }

        #region IsModified変更通知プロパティ
        private bool _IsModified;

        public bool IsModified {
            get { return _IsModified; }
            set {
                if (_IsModified == value)
                    return;
                _IsModified = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        public DisplayProfile()
        {
            PropertyChanged += (s, e) =>
            {
                if (e.PropertyName != "IsModified")
                {
                    IsModified = true;
                }
            };
        }

        public string GetResourceString()
        {
            var sb = new StringBuilder();
            foreach (var res in Resources)
            {
                sb.Append(res.CPU).Append(":")
                    .Append(res.HDD).Append(":")
                    .Append(res.GPU).AppendLine();
            }
            return sb.ToString();
        }

        public void SetResourceFromString(string res)
        {
            var raw = res.Split(new string[] { "\r\n", "\r", "\n", ":" }, StringSplitOptions.None)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => int.Parse(s)).ToArray();
            if (raw.Length == DisplayResource.MAX * 3)
            {
                for (int i = 0; i < DisplayResource.MAX; i++)
                {
                    Resources[i].CPU = raw[i * 3 + 0];
                    Resources[i].HDD = raw[i * 3 + 1];
                    Resources[i].GPU = raw[i * 3 + 2];
                }
            }
        }

        #region CopyResourceCommand
        private ViewModelCommand _CopyResourceCommand;

        public ViewModelCommand CopyResourceCommand {
            get {
                if (_CopyResourceCommand == null)
                {
                    _CopyResourceCommand = new ViewModelCommand(CopyResource);
                }
                return _CopyResourceCommand;
            }
        }

        public void CopyResource()
        {
            try
            {
                Clipboard.SetText(GetResourceString());
            }
            catch { }
        }
        #endregion

        #region PasteResourceCommand
        private ViewModelCommand _PasteResourceCommand;

        public ViewModelCommand PasteResourceCommand {
            get {
                if (_PasteResourceCommand == null)
                {
                    _PasteResourceCommand = new ViewModelCommand(PastResource);
                }
                return _PasteResourceCommand;
            }
        }

        public void PastResource()
        {
            try
            {
                SetResourceFromString(Clipboard.GetText());
            }
            catch { }
        }
        #endregion

        #region CopySettingTextCommand
        private ViewModelCommand _CopySettingTextCommand;

        public ViewModelCommand CopySettingTextCommand
        {
            get
            {
                if (_CopySettingTextCommand == null)
                {
                    _CopySettingTextCommand = new ViewModelCommand(CopySettingText);
                }
                return _CopySettingTextCommand;
            }
        }

        public void CopySettingText()
        {
            try
            {
                Clipboard.SetText(ToLongString());
            }
            catch { }
        }
        #endregion

        public void UpdateWarningText()
        {
            StringBuilder sb = new StringBuilder();
            if (Data.EncoderType == EncoderType.QSVEnc && Data.TwoPass)
            {
                sb.Append("QSVEncは2パスに対応していません\r\n");
            }
            if (Data.EncoderType == EncoderType.NVEnc && Data.TwoPass)
            {
                sb.Append("NVEncは2パスに対応していません\r\n");
            }
            if (Data.EncoderType == EncoderType.VCEEnc && Data.TwoPass)
            {
                sb.Append("VCEEncは2パスに対応していません\r\n");
            }
            if (Data.EncoderType == EncoderType.SVTAV1 && Data.TwoPass)
            {
                sb.Append("SVTAV1は2パスに対応していません\r\n");
            }
            if (Data.EncoderType == EncoderType.x262
                && Data.OutputFormat != FormatType.MKV && Data.OutputFormat != FormatType.TSREPLACE)
            {
                sb.Append("x262はMKVまたはTS (replace)出力でのみ使用できます\r\n");
            }
            if (Data.TwoPass && Data.EncoderParallel > 1)
            {
                sb.Append("2パスエンコード時はエンコード分割並列を使用できません (分割並列数は1として扱われます)\r\n");
            }
            if (Data.EnableNicoJK && Data.NicoJKFormats.Any(s => s) == false)
            {
                sb.Append("ニコニコ実況コメントのフォーマットが１つも選択されていません。選択がない場合、出力されません\r\n");
            }
            if (Data.OutputFormat == FormatType.M2TS || Data.OutputFormat == FormatType.TS)
            {
                if (Data.EncoderType == EncoderType.x265 ||
                    ((Data.EncoderType != EncoderType.x264) && (EncoderOption?.Contains("hevc") ?? false)))
                {
                    sb.Append("tsMuxeR 2.6.12はHEVCを正しくmuxできない不具合があるのでご注意ください\r\n");
                }
            }
            if (Data.EncoderType == EncoderType.NVEnc)
            {
                var mes = "GeForceではNVEncによる同時エンコードは8つまでに制限されています\r\n";
                int maxNVEncParallel = 8;
                if ((Model.Setting?.NumParallel ?? 0) >= (maxNVEncParallel+1))
                {
                    if (Model.Setting?.SchedulingEnabled ?? false)
                    {
                        var encodeRes = Data.ReqResources[(int)ResourcePhase.Encode];
                        if (encodeRes.CPU * (maxNVEncParallel+1) <= 100 && encodeRes.HDD * (maxNVEncParallel+1) <= 100 && encodeRes.GPU * (maxNVEncParallel+1) <= 100)
                        {
                            sb.Append(mes);
                        }
                    }
                    else
                    {
                        sb.Append(mes);
                    }
                }
            }
            SettingWarningText = sb.ToString();
        }

        public void SetEncoderOptions(string X264Option, string X265Option, string QSVEncOption, string NVEncOption, string X262Option)
        {
            if (X264Option != Data.X264Option || X265Option != Data.X265Option ||
                QSVEncOption != Data.QSVEncOption || NVEncOption != Data.NVEncOption || X262Option != Data.X262Option)
            {
                Data.X264Option = X264Option;
                Data.X265Option = X265Option;
                Data.QSVEncOption = QSVEncOption;
                Data.NVEncOption = NVEncOption;
                Data.X262Option = X262Option;
                RaisePropertyChanged("EncoderOption");
            }
        }

        private void UpdateBitrate()
        {
            RaisePropertyChanged("Bitrate18MPEG2");
            RaisePropertyChanged("Bitrate12MPEG2");
            RaisePropertyChanged("Bitrate7MPEG2");
            RaisePropertyChanged("Bitrate18H264");
            RaisePropertyChanged("Bitrate12H264");
            RaisePropertyChanged("Bitrate7H264");
        }

        private double CalcBitrate(double src, int encoder)
        {
            double baseBitRate = BitrateA * src + BitrateB;
            switch (encoder)
            {
                case 0:
                    return baseBitRate;
                case 1:
                    return baseBitRate * BitrateH264;
            }
            return 0;
        }

        private string BitrateString(double src, int encoder)
        {
            return ((int)CalcBitrate(src, encoder)).ToString() + "Kbps";
        }

        public string Bitrate18MPEG2 { get { return BitrateString(18000, 0); } }
        public string Bitrate12MPEG2 { get { return BitrateString(12000, 0); } }
        public string Bitrate7MPEG2 { get { return BitrateString(7000, 0); } }
        public string Bitrate18H264 { get { return BitrateString(18000, 1); } }
        public string Bitrate12H264 { get { return BitrateString(12000, 1); } }
        public string Bitrate7H264 { get { return BitrateString(7000, 1); } }

        public static string GetProfileName(object item)
        {
            var name = (item as DisplayProfile)?.Data?.Name ??
                (item as DisplayAutoSelect)?.Model?.Name;
            if (item is DisplayAutoSelect)
            {
                name = ServerSupport.AUTO_PREFIX + name;
            }
            return name;
        }

        public string ToLongString()
        {
            return Data.ToLongString();
        }
    }

    public class DisplayService : NotificationObject
    {
        public ClientModel Model { get; set; }

        #region Data変更通知プロパティ
        private ServiceSettingElement _Data;

        public ServiceSettingElement Data
        {
            get { return _Data; }
            set
            {
                //if (_Data == value)
                //    return;
                _Data = value;

                _LogoList = null;
                RaisePropertyChanged("LogoList");
                RaisePropertyChanged();
            }
        }
        #endregion

        #region LogoList変更通知プロパティ
        private DisplayLogo[] _LogoList;

        public DisplayLogo[] LogoList
        {
            get
            {
                if (_LogoList == null)
                {
                    _LogoList = Data.LogoSettings
                        .Where(s => s.Exists).Select(s => new DisplayLogo()
                        {
                            Model = Model,
                            Setting = s,
                            From = s.From,
                            To = s.To,
                        }).ToArray();

                    // ロゴデータをリクエスト
                    foreach (var logo in _LogoList)
                    {
                        if (logo.Setting.FileName != LogoSetting.NO_LOGO)
                        {
                            Model.RequestLogoData(logo.Setting.FileName);
                        }
                    }
                }
                return _LogoList;
            }
        }
        #endregion

        #region JlsCommandFile変更通知プロパティ
        public string JlsCommandFile
        {
            get { return Data.JLSCommand; }
            set
            {
                if (Data.JLSCommand == value)
                    return;
                Data.JLSCommand = value;
                RaisePropertyChanged();
                Model.UpdateService(this);
            }
        }
        #endregion

        #region JlsArgs変更通知プロパティ
        public string JLSOption
        {
            get { return Data.JLSOption; }
            set
            {
                if (Data.JLSOption == value)
                    return;
                Data.JLSOption = value;
                RaisePropertyChanged();
                Model.UpdateService(this);
            }
        }
        #endregion

        public override string ToString()
        {
            return Data.ServiceName + "(" + Data.ServiceId + ")";
        }
    }

    public class DisplayLogo : NotificationObject
    {
        public ClientModel Model { get; set; }

        public LogoSetting Setting { get; set; }

        #region Enabled変更通知プロパティ
        public bool Enabled
        {
            get { return Setting.Enabled; }
            set
            {
                if (Setting.Enabled == value)
                    return;
                Setting.Enabled = value;
                RaisePropertyChanged();
                Model.UpdateLogo(this);
            }
        }
        #endregion

        #region Data変更通知プロパティ
        private LogoData _Data;

        public LogoData Data
        {
            get { return _Data; }
            set
            {
                if (_Data == value)
                    return;
                _Data = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region From変更通知プロパティ
        private DateTime _From;

        public DateTime From
        {
            get { return _From; }
            set
            {
                if (_From == value)
                    return;
                _From = value;
                RaisePropertyChanged();
                RaisePropertyChanged("DateChanged");
            }
        }
        #endregion

        #region To変更通知プロパティ
        private DateTime _To;

        public DateTime To
        {
            get { return _To; }
            set
            {
                if (_To == value)
                    return;
                _To = value;
                RaisePropertyChanged();
                RaisePropertyChanged("DateChanged");
            }
        }
        #endregion

        #region DateChanged変更通知プロパティ
        public bool DateChanged
        {
            get { return Setting.From != _From || Setting.To != _To; }
        }
        #endregion

        public string ToDateString
        {
            get { return Setting.To.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture); }
        }

        public string FromDateString
        {
            get { return Setting.From.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture); }
        }

        public void ApplyDate()
        {
            Setting.From = _From;
            Setting.To = _To;
            Model.UpdateLogo(this);
        }
    }

    public class DisplayGPUResource : NotificationObject
    {
        public Setting Model { get; set; }
        public int Index { get; set; }
        public int DisplayIndex { get { return Index + 1; } }

        #region Max変更通知プロパティ
        public int Max {
            get {
                if(Model?.MaxGPUResources == null)
                {
                    return 0;
                }
                return Model.MaxGPUResources[Index];
            }
            set {
                if (Model?.MaxGPUResources == null)
                    return;
                if (Model.MaxGPUResources[Index] == value)
                    return;
                Model.MaxGPUResources[Index] = value;
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class DisplayRunHour : NotificationObject
    {
        public Setting Model { get; set; }
        public int Hour { get; set; }
        public string HourText { get { return string.Format("{0:00}:00-{0:00}:59", Hour); } }

        #region Enabled変更通知プロパティ
        public bool Enabled {
            get {
                if (Model?.RunHours == null)
                {
                    return true;
                }
                return Model.RunHours[Hour];
            }
            set {
                if (Model?.RunHours == null)
                    return;
                if (Model.RunHours[Hour] == value)
                    return;
                Model.RunHours[Hour] = value;
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class DisplaySetting : NotificationObject
    {
        public Setting Model { get; set; }

        public DisplayGPUResource[] GPUResources { get; private set; }

        public DisplayRunHour[] RunHours { get; private set; }

        private void RefreshGPUResources()
        {
            GPUResources = Enumerable.Range(0, Model.NumGPU).Select(
                i => new DisplayGPUResource() { Model = Model, Index = i }).ToArray();
            RaisePropertyChanged("GPUResources");
        }

        public void Refresh()
        {
            RefreshGPUResources();

            RunHours = Enumerable.Range(0, 24).Select(
                i => new DisplayRunHour() { Model = Model, Hour = i }).ToArray();
            RaisePropertyChanged("RunHours");
        }

        private bool _isServerLinux = false;

        #region IsServerLinux変更通知プロパティ
        public bool IsServerLinux {
            get { return _isServerLinux; }
            set {
                if (_isServerLinux == value)
                    return;
                _isServerLinux = value;
                RaisePropertyChanged();
                RaisePropertyChanged("AudioEncoderList");
            }
        }
        #endregion

        #region WorkPath変更通知プロパティ
        public string WorkPath
        {
            get { return Model.WorkPath; }
            set
            {
                if (Model.WorkPath == value)
                    return;
                Model.WorkPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NumParallel変更通知プロパティ
        public int NumParallel
        {
            get { return Model.NumParallel; }
            set
            {
                if (Model.NumParallel == value)
                    return;
                Model.NumParallel = value;
                RaisePropertyChanged("NumParallelIndex");
                RaisePropertyChanged();
            }
        }

        private List<int> NumParallelList = new List<int>() {
            1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 100, 120
        };

        public int NumParallelIndex {
            get { return NumParallelList.IndexOf(Model.NumParallel); }
            set {
                var numParallel = NumParallelList[value];
                if (Model.NumParallel == numParallel)
                    return;
                Model.NumParallel = numParallel;
                RaisePropertyChanged("NumParallel");
                RaisePropertyChanged();
            }
        }
        #endregion

        private int _lastNumParallelLogoAnalysisManual = 1;

        private void UpdateLastNumParallelLogoAnalysisManual()
        {
            if (Model.NumParallelLogoAnalysis > 0)
            {
                _lastNumParallelLogoAnalysisManual = Model.NumParallelLogoAnalysis;
            }
        }

        private void NotifyNumParallelLogoAnalysisChanged()
        {
            RaisePropertyChanged(nameof(NumParallelLogoAnalysis));
            RaisePropertyChanged(nameof(IsNumParallelLogoAnalysisAuto));
            RaisePropertyChanged(nameof(IsNumParallelLogoAnalysisManual));
            RaisePropertyChanged(nameof(NumParallelLogoAnalysisValue));
        }

        #region NumParallelLogoAnalysis変更通知プロパティ
        public int NumParallelLogoAnalysis
        {
            get { return Model.NumParallelLogoAnalysis; }
            set
            {
                if (Model.NumParallelLogoAnalysis == value)
                    return;
                Model.NumParallelLogoAnalysis = value;
                UpdateLastNumParallelLogoAnalysisManual();
                NotifyNumParallelLogoAnalysisChanged();
            }
        }

        public bool IsNumParallelLogoAnalysisAuto
        {
            get { return Model.NumParallelLogoAnalysis <= 0; }
            set
            {
                var isAuto = Model.NumParallelLogoAnalysis <= 0;
                if (isAuto == value)
                    return;

                if (value)
                {
                    UpdateLastNumParallelLogoAnalysisManual();
                    Model.NumParallelLogoAnalysis = 0;
                }
                else
                {
                    if (Model.NumParallelLogoAnalysis <= 0)
                    {
                        Model.NumParallelLogoAnalysis = Math.Max(1, _lastNumParallelLogoAnalysisManual);
                    }
                    UpdateLastNumParallelLogoAnalysisManual();
                }

                NotifyNumParallelLogoAnalysisChanged();
            }
        }

        public bool IsNumParallelLogoAnalysisManual
        {
            get { return !IsNumParallelLogoAnalysisAuto; }
        }

        public int NumParallelLogoAnalysisValue
        {
            get
            {
                if (Model.NumParallelLogoAnalysis > 0)
                {
                    _lastNumParallelLogoAnalysisManual = Math.Max(1, Model.NumParallelLogoAnalysis);
                    return _lastNumParallelLogoAnalysisManual;
                }
                return Math.Max(1, _lastNumParallelLogoAnalysisManual);
            }
            set
            {
                var newValue = Math.Max(1, value);
                if (Model.NumParallelLogoAnalysis == newValue)
                    return;
                Model.NumParallelLogoAnalysis = newValue;
                UpdateLastNumParallelLogoAnalysisManual();
                NotifyNumParallelLogoAnalysisChanged();
            }
        }
        #endregion

        #region AmatsukazePath変更通知プロパティ
        public string AmatsukazePath
        {
            get { return Model.AmatsukazePath; }
            set
            {
                if (Model.AmatsukazePath == value)
                    return;
                Model.AmatsukazePath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region X264Path変更通知プロパティ
        public string X264Path
        {
            get { return Model.X264Path; }
            set
            {
                if (Model.X264Path == value)
                    return;
                Model.X264Path = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region X262Path変更通知プロパティ
        public string X262Path
        {
            get { return Model.X262Path; }
            set
            {
                if (Model.X262Path == value)
                    return;
                Model.X262Path = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region X265Path変更通知プロパティ
        public string X265Path
        {
            get { return Model.X265Path; }
            set
            {
                if (Model.X265Path == value)
                    return;
                Model.X265Path = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region QSVEncPath変更通知プロパティ
        public string QSVEncPath
        {
            get { return Model.QSVEncPath; }
            set
            {
                if (Model.QSVEncPath == value)
                    return;
                Model.QSVEncPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NVEncPath変更通知プロパティ
        public string NVEncPath
        {
            get { return Model.NVEncPath; }
            set
            {
                if (Model.NVEncPath == value)
                    return;
                Model.NVEncPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region VCEEncPath変更通知プロパティ
        public string VCEEncPath {
            get { return Model.VCEEncPath; }
            set { 
                if (Model.VCEEncPath == value)
                    return;
                Model.VCEEncPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SVTAV1Path変更通知プロパティ
        public string SVTAV1Path {
            get { return Model.SVTAV1Path; }
            set { 
                if (Model.SVTAV1Path == value)
                    return;
                Model.SVTAV1Path = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MuxerPath変更通知プロパティ
        public string MuxerPath
        {
            get { return Model.MuxerPath; }
            set
            {
                if (Model.MuxerPath == value)
                    return;
                Model.MuxerPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MKVMergePath変更通知プロパティ
        public string MKVMergePath
        {
            get { return Model.MKVMergePath; }
            set
            {
                if (Model.MKVMergePath == value)
                    return;
                Model.MKVMergePath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TimelineEditorPath変更通知プロパティ
        public string TimelineEditorPath
        {
            get { return Model.TimelineEditorPath; }
            set
            {
                if (Model.TimelineEditorPath == value)
                    return;
                Model.TimelineEditorPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MP4BoxPath変更通知プロパティ
        public string MP4BoxPath
        {
            get { return Model.MP4BoxPath; }
            set
            {
                if (Model.MP4BoxPath == value)
                    return;
                Model.MP4BoxPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ChapterExePath変更通知プロパティ
        public string ChapterExePath
        {
            get { return Model.ChapterExePath; }
            set
            {
                if (Model.ChapterExePath == value)
                    return;
                Model.ChapterExePath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region JoinLogoScpPath変更通知プロパティ
        public string JoinLogoScpPath
        {
            get { return Model.JoinLogoScpPath; }
            set
            {
                if (Model.JoinLogoScpPath == value)
                    return;
                Model.JoinLogoScpPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TsReadExPath変更通知プロパティ

        public string TsReadExPath {
            get { return Model.TsReadExPath; }
            set { 
                if (Model.TsReadExPath == value)
                    return;
                Model.TsReadExPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region B24ToVttPath変更通知プロパティ

        public string B24ToVttPath {
            get { return Model.B24ToVttPath; }
            set { 
                if (Model.B24ToVttPath == value)
                    return;
                Model.B24ToVttPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PsisiarcPath変更通知プロパティ

        public string PsisiarcPath {
            get { return Model.PsisiarcPath; }
            set {
                if (Model.PsisiarcPath == value)
                    return;
                Model.PsisiarcPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NicoConvASSPath変更通知プロパティ
        public string NicoConvASSPath
        {
            get { return Model.NicoConvASSPath; }
            set
            {
                if (Model.NicoConvASSPath == value)
                    return;
                Model.NicoConvASSPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NicoJKAssPath変更通知プロパティ
        public string NicoJKAssPath
        {
            get { return Model.NicoJKAssPath; }
            set
            {
                if (Model.NicoJKAssPath == value)
                    return;
                Model.NicoJKAssPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TsReplacePath変更通知プロパティ
        public string TsReplacePath
        {
            get { return Model.TsReplacePath; }
            set
            {
                if (Model.TsReplacePath == value)
                    return;
                Model.TsReplacePath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TsMuxeRPath変更通知プロパティ
        public string TsMuxeRPath
        {
            get { return Model.TsMuxeRPath; }
            set
            {
                if (Model.TsMuxeRPath == value)
                    return;
                Model.TsMuxeRPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SCRenamePath変更通知プロパティ
        public string SCRenamePath {
            get { return Model.SCRenamePath; }
            set { 
                if (Model.SCRenamePath == value)
                    return;
                Model.SCRenamePath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AutoVfrPath変更通知プロパティ
        public string AutoVfrPath {
            get { return Model.AutoVfrPath; }
            set { 
                if (Model.AutoVfrPath == value)
                    return;
                Model.AutoVfrPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NeroAacEncPath変更通知プロパティ
        public string NeroAacEncPath {
            get { return Model.NeroAacEncPath; }
            set { 
                if (Model.NeroAacEncPath == value)
                    return;
                Model.NeroAacEncPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region QaacPath変更通知プロパティ
        public string QaacPath {
            get { return Model.QaacPath; }
            set { 
                if (Model.QaacPath == value)
                    return;
                Model.QaacPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region FdkaacPath変更通知プロパティ
        public string FdkaacPath {
            get { return Model.FdkaacPath; }
            set { 
                if (Model.FdkaacPath == value)
                    return;
                Model.FdkaacPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region OpusEncPath変更通知プロパティ
        public string OpusEncPath
        {
            get { return Model.OpusEncPath; }
            set
            {
                if (Model.OpusEncPath == value)
                    return;
                Model.OpusEncPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region WhisperPath変更通知プロパティ
        public string WhisperPath
        {
            get { return Model.WhisperPath; }
            set
            {
                if (Model.WhisperPath == value)
                    return;
                Model.WhisperPath = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AlwaysShowDisk変更通知プロパティ
        public string AlwaysShowDisk
        {
            get { return Model.AlwaysShowDisk; }
            set
            {
                if (Model.AlwaysShowDisk == value)
                    return;
                Model.AlwaysShowDisk = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ClearWorkDirOnStart変更通知プロパティ
        public bool ClearWorkDirOnStart
        {
            get { return Model.ClearWorkDirOnStart; }
            set
            {
                if (Model.ClearWorkDirOnStart == value)
                    return;
                Model.ClearWorkDirOnStart = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DeleteTaskWorkDirOnQueueRemove変更通知プロパティ
        public bool DeleteTaskWorkDirOnQueueRemove
        {
            get { return Model.DeleteTaskWorkDirOnQueueRemove; }
            set
            {
                if (Model.DeleteTaskWorkDirOnQueueRemove == value)
                    return;
                Model.DeleteTaskWorkDirOnQueueRemove = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region HideOneSeg変更通知プロパティ
        public bool HideOneSeg
        {
            get { return Model.HideOneSeg; }
            set
            {
                if (Model.HideOneSeg == value)
                    return;
                // GUIの表示にしか関係しないので、
                // 設定の適用ボタンを押したときにサーバに反映されるゆるい同期を採用
                Model.HideOneSeg = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ListStyle変更通知プロパティ
        public int ListStyle {
            get { return Model.ListStyle; }
            set { 
                if (Model.ListStyle == value)
                    return;
                // GUIの表示にしか関係しないので、
                // 設定の適用ボタンを押したときにサーバに反映されるゆるい同期を採用
                Model.ListStyle = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SupressSleep変更通知プロパティ
        public bool SupressSleep
        {
            get { return Model.SupressSleep; }
            set
            {
                if (Model.SupressSleep == value)
                    return;
                Model.SupressSleep = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AffinitySetting変更通知プロパティ
        public int AffinitySetting {
            get { return (int)Model.AffinitySetting; }
            set { 
                if (Model.AffinitySetting == value)
                    return;
                Model.AffinitySetting = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ProcessPriority変更通知プロパティ
        public int ProcessPriority {
            get { return 1 - Model.ProcessPriority; }
            set {
                int newValue = 1 - value;
                if (Model.ProcessPriority == newValue)
                    return;
                Model.ProcessPriority = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SchedulingEnabled変更通知プロパティ
        public bool SchedulingEnabled {
            get { return Model.SchedulingEnabled; }
            set { 
                if (Model.SchedulingEnabled == value)
                    return;
                Model.SchedulingEnabled = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NumGPU変更通知プロパティ
        public int NumGPU {
            get { return Model.NumGPU; }
            set { 
                if (Model.NumGPU == value)
                    return;
                Model.NumGPU = value;
                RefreshGPUResources();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EnableX265VFRTimeFactor変更通知プロパティ
        public bool EnableX265VFRTimeFactor
        {
            get { return Model.EnableX265VFRTimeFactor; }
            set
            {
                if (Model.EnableX265VFRTimeFactor == value)
                    return;
                Model.EnableX265VFRTimeFactor = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region X265VFRTimeFactor変更通知プロパティ
        public double X265VFRTimeFactor {
            get { return Model.X265VFRTimeFactor; }
            set {
                if (Model.X265VFRTimeFactor == value)
                    return;
                Model.X265VFRTimeFactor = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region LogoPendAsError変更通知プロパティ
        public bool LogoPendAsError
        {
            get { return Model.LogoPendAsError; }
            set
            {
                if (Model.LogoPendAsError == value)
                    return;
                Model.LogoPendAsError = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AutoLogoPendingDisabled変更通知プロパティ
        public bool AutoLogoPendingDisabled
        {
            get { return Model.AutoLogoPendingDisabled; }
            set
            {
                if (Model.AutoLogoPendingDisabled == value)
                    return;
                Model.AutoLogoPendingDisabled = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DumpFilter変更通知プロパティ
        public bool DumpFilter
        {
            get { return Model.DumpFilter; }
            set
            {
                if (Model.DumpFilter == value)
                    return;
                Model.DumpFilter = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region CopyTrimAVS変更通知プロパティ
        public bool CopyTrimAVS
        {
            get { return Model.CopyTrimAVS; }
            set
            {
                if (Model.CopyTrimAVS == value)
                    return;
                Model.CopyTrimAVS = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region OutputChapterExe変更通知プロパティ
        public bool OutputChapterExe
        {
            get { return Model.OutputChapterExe; }
            set
            {
                if (Model.OutputChapterExe == value)
                    return;
                Model.OutputChapterExe = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustPreviewScaleMode変更通知プロパティ
        public int TrimAdjustPreviewScaleMode
        {
            get { return Model.TrimAdjustPreviewScaleMode; }
            set
            {
                var newValue = (value == 0 || value == 1 || value == 2) ? value : 1;
                if (Model.TrimAdjustPreviewScaleMode == newValue)
                    return;
                Model.TrimAdjustPreviewScaleMode = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutPrevEditPoint変更通知プロパティ
        public string TrimAdjustShortcutPrevEditPoint
        {
            get { return Model.TrimAdjustShortcutPrevEditPoint; }
            set
            {
                if (Model.TrimAdjustShortcutPrevEditPoint == value)
                    return;
                Model.TrimAdjustShortcutPrevEditPoint = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutBack4変更通知プロパティ
        public string TrimAdjustShortcutBack4
        {
            get { return Model.TrimAdjustShortcutBack4; }
            set
            {
                if (Model.TrimAdjustShortcutBack4 == value)
                    return;
                Model.TrimAdjustShortcutBack4 = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutBack3変更通知プロパティ
        public string TrimAdjustShortcutBack3
        {
            get { return Model.TrimAdjustShortcutBack3; }
            set
            {
                if (Model.TrimAdjustShortcutBack3 == value)
                    return;
                Model.TrimAdjustShortcutBack3 = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutBack2変更通知プロパティ
        public string TrimAdjustShortcutBack2
        {
            get { return Model.TrimAdjustShortcutBack2; }
            set
            {
                if (Model.TrimAdjustShortcutBack2 == value)
                    return;
                Model.TrimAdjustShortcutBack2 = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutBack1変更通知プロパティ
        public string TrimAdjustShortcutBack1
        {
            get { return Model.TrimAdjustShortcutBack1; }
            set
            {
                if (Model.TrimAdjustShortcutBack1 == value)
                    return;
                Model.TrimAdjustShortcutBack1 = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutForward1変更通知プロパティ
        public string TrimAdjustShortcutForward1
        {
            get { return Model.TrimAdjustShortcutForward1; }
            set
            {
                if (Model.TrimAdjustShortcutForward1 == value)
                    return;
                Model.TrimAdjustShortcutForward1 = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutForward2変更通知プロパティ
        public string TrimAdjustShortcutForward2
        {
            get { return Model.TrimAdjustShortcutForward2; }
            set
            {
                if (Model.TrimAdjustShortcutForward2 == value)
                    return;
                Model.TrimAdjustShortcutForward2 = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutForward3変更通知プロパティ
        public string TrimAdjustShortcutForward3
        {
            get { return Model.TrimAdjustShortcutForward3; }
            set
            {
                if (Model.TrimAdjustShortcutForward3 == value)
                    return;
                Model.TrimAdjustShortcutForward3 = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutForward4変更通知プロパティ
        public string TrimAdjustShortcutForward4
        {
            get { return Model.TrimAdjustShortcutForward4; }
            set
            {
                if (Model.TrimAdjustShortcutForward4 == value)
                    return;
                Model.TrimAdjustShortcutForward4 = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutNextEditPoint変更通知プロパティ
        public string TrimAdjustShortcutNextEditPoint
        {
            get { return Model.TrimAdjustShortcutNextEditPoint; }
            set
            {
                if (Model.TrimAdjustShortcutNextEditPoint == value)
                    return;
                Model.TrimAdjustShortcutNextEditPoint = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustShortcutToggleEditPoint変更通知プロパティ
        public string TrimAdjustShortcutToggleEditPoint
        {
            get { return Model.TrimAdjustShortcutToggleEditPoint; }
            set
            {
                if (Model.TrimAdjustShortcutToggleEditPoint == value)
                    return;
                Model.TrimAdjustShortcutToggleEditPoint = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustMoveFramesBack4変更通知プロパティ
        public int TrimAdjustMoveFramesBack4
        {
            get { return Model.TrimAdjustMoveFramesBack4; }
            set
            {
                var newValue = Math.Max(1, value);
                if (Model.TrimAdjustMoveFramesBack4 == newValue)
                    return;
                Model.TrimAdjustMoveFramesBack4 = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustMoveFramesBack3変更通知プロパティ
        public int TrimAdjustMoveFramesBack3
        {
            get { return Model.TrimAdjustMoveFramesBack3; }
            set
            {
                var newValue = Math.Max(1, value);
                if (Model.TrimAdjustMoveFramesBack3 == newValue)
                    return;
                Model.TrimAdjustMoveFramesBack3 = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustMoveFramesBack2変更通知プロパティ
        public int TrimAdjustMoveFramesBack2
        {
            get { return Model.TrimAdjustMoveFramesBack2; }
            set
            {
                var newValue = Math.Max(1, value);
                if (Model.TrimAdjustMoveFramesBack2 == newValue)
                    return;
                Model.TrimAdjustMoveFramesBack2 = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustMoveFramesForward2変更通知プロパティ
        public int TrimAdjustMoveFramesForward2
        {
            get { return Model.TrimAdjustMoveFramesForward2; }
            set
            {
                var newValue = Math.Max(1, value);
                if (Model.TrimAdjustMoveFramesForward2 == newValue)
                    return;
                Model.TrimAdjustMoveFramesForward2 = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustMoveFramesForward3変更通知プロパティ
        public int TrimAdjustMoveFramesForward3
        {
            get { return Model.TrimAdjustMoveFramesForward3; }
            set
            {
                var newValue = Math.Max(1, value);
                if (Model.TrimAdjustMoveFramesForward3 == newValue)
                    return;
                Model.TrimAdjustMoveFramesForward3 = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustMoveFramesForward4変更通知プロパティ
        public int TrimAdjustMoveFramesForward4
        {
            get { return Model.TrimAdjustMoveFramesForward4; }
            set
            {
                var newValue = Math.Max(1, value);
                if (Model.TrimAdjustMoveFramesForward4 == newValue)
                    return;
                Model.TrimAdjustMoveFramesForward4 = newValue;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TrimAdjustDeleteCmTask変更通知プロパティ
        public bool TrimAdjustDeleteCmTask
        {
            get { return Model.TrimAdjustDeleteCmTask; }
            set
            {
                if (Model.TrimAdjustDeleteCmTask == value)
                    return;
                Model.TrimAdjustDeleteCmTask = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ConsoleFont変更通知プロパティ
        public System.Windows.Media.FontFamily ConsoleFont
        {
            get { return new System.Windows.Media.FontFamily(Model.ConsoleFontFamilyName); }
            set
            {
                if (Model.ConsoleFontFamilyName == value.Source) { return; }
                Model.ConsoleFontFamilyName = value.Source;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PauseOnStarted変更通知プロパティ
        public bool PauseOnStarted {
            get { return Model.PauseOnStarted; }
            set { 
                if (Model.PauseOnStarted == value)
                    return;
                Model.PauseOnStarted = value;
                RaisePropertyChanged("PauseOnStarted");
            }
        }
        #endregion

        #region PrintTimePrefix変更通知プロパティ
        public bool PrintTimePrefix {
            get { return Model.PrintTimePrefix; }
            set {
                if (Model.PrintTimePrefix == value)
                    return;
                Model.PrintTimePrefix = value;
                RaisePropertyChanged("PrintTimePrefix");
            }
        }
        #endregion

        #region EnableShutdownAction変更通知プロパティ
        public bool EnableShutdownAction {
            get { return Model.EnableShutdownAction; }
            set { 
                if (Model.EnableShutdownAction == value)
                    return;
                Model.EnableShutdownAction = value;
                RaisePropertyChanged();
            }
        }
        #endregion


        #region DeleteOldLogs変更通知プロパティ
        public bool DeleteOldLogs
        {
            get { return Model.DeleteOldLogs; }
            set
            {
                if (Model.DeleteOldLogs == value)
                    return;
                Model.DeleteOldLogs = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DeleteOldLogsDays変更通知プロパティ
        public int DeleteOldLogsDays
        {
            get { return Model.DeleteOldLogsDays; }
            set
            {
                if (Model.DeleteOldLogsDays == value)
                    return;
                Model.DeleteOldLogsDays = Math.Max(value, 0);
                RaisePropertyChanged();
            }
        }
        #endregion


        #region noActionExe変更通知プロパティ
        public bool noActionExe
        {
            get { return Model.NoActionExe; }
            set
            {
                if (Model.NoActionExe == value)
                    return;
                Model.NoActionExe = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        public string noFinishExeName { get; set; }
        public int noActionExeIndex { get; set; }

        private ObservableCollection<string> _NoActionExeList = new ObservableCollection<string>();


        public ObservableCollection<string> NoActionExeList
        {
            // Model.NoActionExeList から取得する
            get {
                _NoActionExeList.Clear();
                if (Model.NoActionExeList != null)
                {
                    Model.NoActionExeList.ForEach(s => _NoActionExeList.Add(s));
                }
                RaisePropertyChanged("DeleteNoActionExeEnabled");
                return _NoActionExeList;
            }
            set
            {
                if (_NoActionExeList == value)
                    return;
                _NoActionExeList = value;
                Model.NoActionExeList = _NoActionExeList.ToList();
                RaisePropertyChanged();
                RaisePropertyChanged("DeleteNoActionExeEnabled");
            }
        }
        //_NoActionExeListのサイズを返す
        public int NoActionExeListSize
        {
            get { return _NoActionExeList.Count; }
        }

        // _NoActionExeList にstringの値を追加する
        public void AddNoActionExeList()
        {
            int origCount = _NoActionExeList.Count;
            if (string.IsNullOrWhiteSpace(noFinishExeName))
                return;
            if (_NoActionExeList.Contains(noFinishExeName))
                return;
            _NoActionExeList.Add(noFinishExeName);
            Model.NoActionExeList = _NoActionExeList.ToList();
            RaisePropertyChanged();
            if (origCount == 0)
            {
                RaisePropertyChanged("DeleteNoActionExeEnabled");
            }
        }
        // _NoActionExeListからnoActionExeIndexの位置の値を削除する
        public void RemoveNoActionExeList()
        {
            if (noActionExeIndex < 0 || noActionExeIndex >= _NoActionExeList.Count)
                return;
            _NoActionExeList.RemoveAt(noActionExeIndex);
            Model.NoActionExeList = _NoActionExeList.ToList();
            RaisePropertyChanged();
            if (_NoActionExeList.Count == 0)
            {
                RaisePropertyChanged("DeleteNoActionExeEnabled");
            }
        }

        public bool DeleteNoActionExeEnabled { get { return NoActionExeListSize > 0; } }

        #region EnableRunHours変更通知プロパティ
        public bool EnableRunHours {
            get { return Model.EnableRunHours; }
            set { 
                if (Model.EnableRunHours == value)
                    return;
                Model.EnableRunHours = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region RunHoursSuspendEncodersIndex変更通知プロパティ
        public string[] RunHoursSuspendEncodersList { get; private set; } = new string[]
        {
            "キューのみ", "キューと実行中のエンコーダの両方"
        };

        public int RunHoursSuspendEncodersIndex {
            get { return Model.RunHoursSuspendEncoders ? 1 : 0; }
            set {
                var valuei = (value == 0) ? false : true;
                if (Model.RunHoursSuspendEncoders == valuei)
                    return;
                Model.RunHoursSuspendEncoders = valuei;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ExclusiveBatExec変更通知プロパティ
        public bool ExclusiveBatExec
        {
            get { return Model.ExclusiveBatExec; }
            set
            {
                if (Model.ExclusiveBatExec == value)
                    return;
                Model.ExclusiveBatExec = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ExecuteBatchAfterQueue変更通知プロパティ
        public bool ExecuteBatchAfterQueue
        {
            get { return Model.ExecuteBatchAfterQueue; }
            set
            {
                if (Model.ExecuteBatchAfterQueue == value)
                    return;
                Model.ExecuteBatchAfterQueue = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region BatchFileAfterQueuePath変更通知プロパティ
        public string BatchFileAfterQueuePath
        {
            get { return string.IsNullOrEmpty(Model.BatchFileAfterQueuePath) ? "なし" : Model.BatchFileAfterQueuePath; }
            set
            {
                var val = (value == "なし") ? "" : value;
                if (Model.BatchFileAfterQueuePath == val)
                    return;
                Model.BatchFileAfterQueuePath = val;
                RaisePropertyChanged();
            }
        }
        #endregion

    }

    public class DisplayFinishSetting : NotificationObject
    {
        public ClientModel Model { get; set; }

        public FinishSetting Data { get; set; }

        #region Action変更通知プロパティ
        public int Action {
            get { return (int)Data.Action; }
            set {
                if (Data.Action == (FinishAction)value)
                    return;
                Data.Action = (FinishAction)value;
                RaisePropertyChanged();
                Model.SendFinishSetting();
            }
        }
        #endregion
    }

    public class DisplayUIState
    {
        public UIState Model { get; set; }
    }

    public class DisplayMakeScriptData : NotificationObject
    {
        public MakeScriptData Model { get; set; }

        public string LaunchUser
        {
            get { return Model.LaunchUser ?? ""; }
            set
            {
                if (Model.LaunchUser == value) return;
                Model.LaunchUser = value ?? "";
                RaisePropertyChanged();
            }
        }

        #region SelectedProfile変更通知プロパティ
        private object _SelectedProfile;

        public object SelectedProfile
        {
            get { return _SelectedProfile; }
            set
            {
                if (_SelectedProfile == value)
                    return;
                _SelectedProfile = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region OutDir変更通知プロパティ
        public string OutDir
        {
            get { return Model.OutDir; }
            set
            {
                if (Model.OutDir == value)
                    return;
                Model.OutDir = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NasDir変更通知プロパティ
        public string NasDir
        {
            get { return Model.NasDir; }
            set
            {
                if (Model.NasDir == value)
                    return;
                Model.NasDir = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsNasEnabled変更通知プロパティ
        public bool IsNasEnabled
        {
            get { return Model.IsNasEnabled; }
            set
            {
                if (Model.IsNasEnabled == value)
                    return;
                Model.IsNasEnabled = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsWakeOnLan変更通知プロパティ
        public bool IsWakeOnLan
        {
            get { return Model.IsWakeOnLan; }
            set
            {
                if (Model.IsWakeOnLan == value)
                    return;
                Model.IsWakeOnLan = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MoveAfter変更通知プロパティ
        public bool MoveAfter
        {
            get { return Model.MoveAfter; }
            set
            {
                if (Model.MoveAfter == value)
                    return;
                Model.MoveAfter = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ClearEncoded変更通知プロパティ
        public bool ClearSucceeded
        {
            get { return Model.ClearEncoded; }
            set
            {
                if (Model.ClearEncoded == value)
                    return;
                Model.ClearEncoded = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region WithRelated変更通知プロパティ
        public bool WithRelated
        {
            get { return Model.WithRelated; }
            set
            {
                if (Model.WithRelated == value)
                    return;
                Model.WithRelated = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsDirect変更通知プロパティ
        public bool IsDirect
        {
            get { return Model.IsDirect; }
            set
            {
                if (Model.IsDirect == value)
                    return;
                Model.IsDirect = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Priority変更通知プロパティ
        public int Priority
        {
            get { return Model.Priority; }
            set
            {
                if (Model.Priority == value)
                    return;
                Model.Priority = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AddQueueBat変更通知プロパティ
        public string AddQueueBat
        {
            get { return string.IsNullOrEmpty(Model.AddQueueBat) ? "なし" : Model.AddQueueBat; }
            set
            {
                string val = (value == "なし") ? "" : value;
                if (Model.AddQueueBat == val)
                    return;
                Model.AddQueueBat = val;
                RaisePropertyChanged();
            }
        }
        #endregion

    }

    public class GenreSelectItem : NotificationObject
    {
        public SubGenre Item { get; set; }
        public MainGenreSelectItem MainGenre { get; set; }
        public DisplayCondition Cond { get; set; }

        #region IsChecked変更通知プロパティ
        private bool _IsChecked;

        public bool IsChecked
        {
            get { return _IsChecked; }
            set
            {
                if (_IsChecked == value)
                    return;
                _IsChecked = value;
                MainGenre?.ChildrenUpdated();
                Cond?.ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class MainGenreSelectItem : NotificationObject
    {
        public MainGenre Item { get; set; }
        public List<GenreSelectItem> SubGenres { get; set; }
        public DisplayCondition Cond { get; set; }

        #region IsChecked変更通知プロパティ
        private bool? _IsChecked;

        public bool? IsChecked
        {
            get { return _IsChecked; }
            set
            {
                if (_IsChecked == value)
                    return;
                _IsChecked = value;
                if(value != null)
                {
                    CheckNodes(value == true);
                }
                Cond?.ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        private void CheckNodes(bool value)
        {
            foreach(var item in SubGenres)
            {
                item.IsChecked = value;
            }
        }

        public void ChildrenUpdated()
        {
            if(SubGenres.All(s => s.IsChecked))
            {
                IsChecked = true;
            }
            else if(SubGenres.All(s => !s.IsChecked))
            {
                IsChecked = false;
            }
            else
            {
                IsChecked = null;
            }
        }
    }

    public class ServiceSelectItem : NotificationObject
    {
        public DisplayService Service { get; set; }
        public DisplayCondition Cond { get; set; }

        #region IsChecked変更通知プロパティ
        private bool _IsChecked;

        public bool IsChecked
        {
            get { return _IsChecked; }
            set
            {
                if (_IsChecked == value)
                    return;
                _IsChecked = value;
                Cond?.ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class VideoSizeSelectItem : NotificationObject
    {
        public string Name { get; set; }
        public VideoSizeCondition Item { get; set; }
        public DisplayCondition Cond { get; set; }

        #region IsChecked変更通知プロパティ
        private bool _IsChecked;

        public bool IsChecked
        {
            get { return _IsChecked; }
            set
            {
                if (_IsChecked == value)
                    return;
                _IsChecked = value;
                Cond?.ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion
    }

    public class DisplayCondition : ViewModel
    {
        public static readonly SortedList<VideoSizeCondition, string> VIDEO_SIZE_TABLE = new SortedList<VideoSizeCondition, string>()
        {
            { VideoSizeCondition.FullHD, "1920x1080" },
            { VideoSizeCondition.HD1440, "1440x1080" },
            { VideoSizeCondition.SD, "720x480" },
            { VideoSizeCondition.OneSeg, "320x240" },
        };

        // 最初に外から与える
        public ClientModel Model { get; set; }
        public AutoSelectCondition Item { get; set; }

        // Initializeで初期化
        public List<NotificationObject> GenreItems { get; private set; }
        public ObservableCollection<ServiceSelectItem> ServiceList { get; private set; }
        public List<VideoSizeSelectItem> VideoSizes { get; private set; }

        // Item -> DisplayCondition
        public void Initialize()
        {
            GenreItems = new List<NotificationObject>();
            foreach(var mainEntry in SubGenre.GENRE_TABLE.SelectMany(s => s.Value.MainGenres))
            {
                var main = mainEntry.Value;
                var mainItem = new MainGenreSelectItem()
                {
                    Item = main,
                    SubGenres = new List<GenreSelectItem>()
                };
                GenreItems.Add(mainItem);
                foreach (var subEntry in main.SubGenres)
                {
                    var sub = subEntry.Value;
                    var subItem = new GenreSelectItem()
                    {
                        Item = sub,
                        IsChecked = Item.ContentConditions.Any(s => SubGenre.IsInclude(s, sub.Item)),
                        MainGenre = mainItem,
                        Cond = this
                    };
                    mainItem.SubGenres.Add(subItem);
                    GenreItems.Add(subItem);
                }
                mainItem.ChildrenUpdated();
                mainItem.Cond = this;
            }

            ServiceList = new ObservableViewModelCollection<ServiceSelectItem, DisplayService>(
                Model.ServiceSettings, service => new ServiceSelectItem()
                {
                    Service = service,
                    IsChecked = Item.ServiceIds.Contains(service.Data.ServiceId),
                    Cond = this
                });

            VideoSizes = new List<VideoSizeSelectItem>();
            Func<VideoSizeCondition, VideoSizeSelectItem> NewVideoSize = (item) => {
                return new VideoSizeSelectItem()
                {
                    Name = VIDEO_SIZE_TABLE[item],
                    Item = item,
                    IsChecked = Item.VideoSizes.Any(s => s == item),
                    Cond = this
                };
            };
            VideoSizes.Add(NewVideoSize(VideoSizeCondition.FullHD));
            VideoSizes.Add(NewVideoSize(VideoSizeCondition.HD1440));
            VideoSizes.Add(NewVideoSize(VideoSizeCondition.SD));

            CompositeDisposable.Add(new CollectionChangedEventListener(Model.ServiceSettings, (s, e) =>
            {
                if(ServiceEnabled)
                {
                    // サービスリストが変わったら、表示を変える必要がある可能性があるので更新しておく
                    ApplyCondition();
                }
            }));

            ApplyCondition();
        }

        #region Condition変更通知プロパティ
        private string _Condition;

        public string Condition
        {
            get { return _Condition; }
            set
            {
                if (_Condition == value)
                    return;
                _Condition = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region WarningText変更通知プロパティ
        private string _WarningText;

        public string WarningText
        {
            get { return _WarningText; }
            set
            {
                if (_WarningText == value)
                    return;
                _WarningText = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Description変更通知プロパティ
        public string Description
        {
            get { return Item.Description; }
            set
            {
                if (Item.Description == value)
                    return;
                Item.Description = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SelectedProfile変更通知プロパティ
        private object _SelectedProfile;

        public object SelectedProfile {
            get { return _SelectedProfile ?? "ペンディングにする"; }
            set { 
                if (_SelectedProfile == value)
                    return;
                _SelectedProfile = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Priority変更通知プロパティ
        public object Priority
        {
            get {
                if(Item.Priority == 0)
                {
                    return "デフォルト";
                }
                return Item.Priority;
            }
            set
            {
                int ival = (value as int?) ?? 0;
                if (Item.Priority == ival)
                    return;
                Item.Priority = ival;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region FileNameEnabled変更通知プロパティ
        public bool FileNameEnabled {
            get { return Item.FileNameEnabled; }
            set { 
                if (Item.FileNameEnabled == value)
                    return;
                Item.FileNameEnabled = value;
                ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region FileName変更通知プロパティ
        public string FileName {
            get { return Item.FileName; }
            set { 
                if (Item.FileName == value)
                    return;
                Item.FileName = value;
                ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ContentConditionEnabled変更通知プロパティ
        public bool ContentConditionEnabled
        {
            get { return Item.ContentConditionEnabled; }
            set
            {
                if (Item.ContentConditionEnabled == value)
                    return;
                Item.ContentConditionEnabled = value;
                ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MatchAllGenres変更通知プロパティ
        public bool MatchAllGenres
        {
            get { return Item.MatchAllGenres; }
            set
            {
                if (Item.MatchAllGenres == value)
                    return;
                Item.MatchAllGenres = value;
                ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ServiceEnabled変更通知プロパティ
        public bool ServiceEnabled
        {
            get { return Item.ServiceIdEnabled; }
            set
            {
                if (Item.ServiceIdEnabled == value)
                    return;
                Item.ServiceIdEnabled = value;
                ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region VideoSizeEnabled変更通知プロパティ
        public bool VideoSizeEnabled
        {
            get { return Item.VideoSizeEnabled; }
            set
            {
                if (Item.VideoSizeEnabled == value)
                    return;
                Item.VideoSizeEnabled = value;
                ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region TagEnabled変更通知プロパティ
        public bool TagEnabled {
            get { return Item.TagEnabled; }
            set { 
                if (Item.TagEnabled == value)
                    return;
                Item.TagEnabled = value;
                ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Tag変更通知プロパティ
        public string Tag {
            get { return Item.Tag; }
            set { 
                if (Item.Tag == value)
                    return;
                Item.Tag = value;
                ApplyCondition();
                RaisePropertyChanged();
            }
        }
        #endregion

        // 有効な必要な項目だけ抜き出す
        private static GenreItem SelectItemToGenreItem(NotificationObject s)
        {
            var main = s as MainGenreSelectItem;
            var sub = s as GenreSelectItem;
            if (main != null)
            {
                if (main.IsChecked == true)
                {
                    return main.Item.Item;
                }
            }
            else
            {
                if (sub.MainGenre.IsChecked == true)
                {
                    // 親ジャンルが選択されていれば自分はなくていい
                    return null;
                }
                if (sub.IsChecked == true)
                {
                    return sub.Item.Item;
                }
            }
            return null;
        }

        public void ApplyCondition()
        {
            bool never = false;
            WarningText = "";
            var conds = new List<string>();
            if (Item.TagEnabled)
            {
                conds.Add("タグ「" + Item.Tag + "」を含む");
            }
            if (Item.FileNameEnabled)
            {
                conds.Add("ファイル名に「" + Item.FileName + "」を含む");
            }
            if(Item.ContentConditionEnabled)
            {
                var cond = string.Join(",", GenreItems.Where(s => s is MainGenreSelectItem)
                    .Select(m =>
                    {
                        var main = m as MainGenreSelectItem;
                        if (main.IsChecked == true)
                        {
                            return main.Item.Name;
                        }
                        if (main.IsChecked == false)
                        {
                            return null;
                        }
                        return main.Item.Name + "(" + string.Join(",", main.SubGenres
                            .Where(s => s.IsChecked).Select(s => s.Item.Name)) + ")";
                    }).Where(s => s != null));
                if(string.IsNullOrEmpty(cond))
                {
                    cond = "該当ジャンルなし";
                    never = true;
                }
                else
                {
                    cond = "ジャンル:" + cond;
                    if (Item.MatchAllGenres)
                    {
                        cond += "（全ジャンル対象）";
                    }
                }
                conds.Add(cond);
            }
            if(Item.ServiceIdEnabled)
            {
                var cond = string.Join(",",
                    ServiceList.Where(s => s.IsChecked).Select(s => s.Service.ToString()));
                if (string.IsNullOrEmpty(cond))
                {
                    cond = "該当チャンネルなし";
                    never = true;
                }
                else
                {
                    cond = "チャンネル:" + cond;
                }
                conds.Add(cond);
            }
            if (Item.VideoSizeEnabled)
            {
                var cond = string.Join(",",
                    VideoSizes.Where(s => s.IsChecked).Select(s => s.Name));
                if (string.IsNullOrEmpty(cond))
                {
                    cond = "該当サイズなし";
                    never = true;
                }
                else
                {
                    cond = "映像サイズ:" + cond;
                }
                conds.Add(cond);
            }
            if(conds.Count == 0)
            {
                conds.Add("無条件（常に条件を満たす）");
            }
            else if(never)
            {
                WarningText = "この条件を満たすことはありません";
            }
            Condition = string.Join(" かつ ", conds);
        }

        // DisplayCondition -> Item
        public void UpdateItem()
        {
            Item.ContentConditions = GenreItems
                .Select(SelectItemToGenreItem).Where(s => s != null).ToList();
            // 今のサービスリストにないサービスは含める
            Item.ServiceIds = Item.ServiceIds.Where(id => !ServiceList.Any(s => s.Service.Data.ServiceId == id))
                .Concat(ServiceList.Where(s => s.IsChecked).Select(s => s.Service.Data.ServiceId)).ToList();
            Item.VideoSizes = VideoSizes.Where(s => s.IsChecked).Select(s => s.Item).ToList();
            Item.Profile = (SelectedProfile as DisplayProfile)?.Data?.Name;
        }
    }

    public class DisplayAutoSelect : NotificationObject
    {
        public AutoSelectProfile Model { get; set; }

        #region Name変更通知プロパティ
        public string Name {
            get { return Model.Name; }
            set { 
                if (Model.Name == value)
                    return;
                Model.Name = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Conditions変更通知プロパティ
        public ObservableCollection<DisplayCondition> _Conditions = new ObservableCollection<DisplayCondition>();

        public ObservableCollection<DisplayCondition> Conditions
        {
            get { return _Conditions; }
            set
            {
                if (_Conditions == value)
                    return;
                _Conditions = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SelectedIndex変更通知プロパティ
        private int _SelectedIndex = -1;

        // 更新されたときにアイテムを追跡する術がないので順番で覚えておく
        public int SelectedIndex
        {
            get { return _SelectedIndex; }
            set
            {
                if (_SelectedIndex == value)
                    return;
                _SelectedIndex = value;
                RaisePropertyChanged();
                RaisePropertyChanged("SelectedCondition");
            }
        }

        public DisplayCondition SelectedCondition
        {
            get
            {
                if(_SelectedIndex >= 0 && _SelectedIndex < Conditions.Count) {
                    return Conditions[_SelectedIndex];
                }
                return null;
            }
        }
        #endregion

        public override string ToString()
        {
            return Model.Name;
        }
    }

    // デフォルトJLSコマンドファイル選択用のプレースホルダ
    public class DefaultJLSCommand { }
}
