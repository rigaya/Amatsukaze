using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using System.Threading;
using System.IO;

using Livet;
using Amatsukaze.Server;
using System.Collections.ObjectModel;
using System.Threading.Tasks.Dataflow;
using System.Windows.Data;
using Livet.Commands;
using System.Windows;
using System.ComponentModel;
using System.Net;
using System.Windows.Shell;
using System.Text.Json;
using Microsoft.Win32;
using System.Windows.Media;
using Amatsukaze.Lib;
using System.Net.Http;
using System.Windows.Threading;

namespace Amatsukaze.Models
{
    public class ClientModel : NotificationObject, IUserClient, ISleepCancel, IDisposable
    {
        /*
         * NotificationObjectはプロパティ変更通知の仕組みを実装したオブジェクトです。
         */
        [DataContract]
        private class ClientData : IExtensibleDataObject
        {
            [DataMember]
            public string ServerIP;
            [DataMember]
            public int ServerPort;
            // スタンドアロンで前回待てたWebUIポート。使えなくなったらサーバー側で破棄される。
            [DataMember]
            public int RestApiPort;
            [DataMember]
            public byte[] windowPlacement;
            [DataMember]
            public string ThemePreference; // "Auto" | "Standard" | "Light" | "Dark"
            [DataMember]
            public double FontSize; // アプリ全体の既定フォントサイズ

            public ExtensionDataObject ExtensionData { get; set; }
        }

        private ClientData appData;
        public IEncodeServer Server { get; private set; }
        public Task CommTask { get; private set; }
        private ServerLock lockFile;

        // 起動引数の接続先は保存済み設定から分離する。
        private string temporaryServerIP;
        private int temporaryServerPort;
        private ServerInfo serverInfo = new ServerInfo();
        private State state = new State();

        public Func<object, string, Task> ServerAddressRequired;
        public Action FinishRequested;

        private BufferBlock<string> requestLogoQ = new BufferBlock<string>();
        private Task requestLogoThread;

        private string currentNewProfile;
        private string currentNewAutoSelect;

        private const int ReceiveLogLimit = 5;
        // サーバー側の /api/update/status はメモリ上の状態を返すだけでネットワークアクセスを伴わないため、
        // 接続直後は10秒間隔で3回ポーリングして起動時チェックへ追い付き、その後は5分間隔で更新する。
        private static readonly TimeSpan UpdateStatusCatchUpInterval = TimeSpan.FromSeconds(10);
        private const int UpdateStatusCatchUpCount = 3;
        private static readonly TimeSpan UpdateStatusRefreshInterval = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan UpdateStatusRequestTimeout = TimeSpan.FromSeconds(5);
        private readonly Dictionary<string, int> receiveLogCounter = new Dictionary<string, int>();
        private readonly DispatcherTimer updateStatusTimer;
        private int updateStatusCatchUpRemaining;
        private int updateStatusRefreshRunning;

        private void TraceReceive(string name, string detail = null)
        {
            int count = 0;
            if (receiveLogCounter.TryGetValue(name, out count) == false)
            {
                count = 0;
            }
            count++;
            receiveLogCounter[name] = count;

            if (count <= ReceiveLogLimit)
            {
                var message = detail == null
                    ? $"[ClientModel] 受信({name})#{count}"
                    : $"[ClientModel] 受信({name})#{count}: {detail}";
                Util.AddLog(message, null);

                if (count == ReceiveLogLimit)
                {
                    Util.AddLog($"[ClientModel] 受信({name})ログはここまで（以降省略）", null);
                }
            }
        }

        public ServerInfo ServerInfo {
            get { return serverInfo; }
        }

        public bool IsStandalone {
            get {
                return App.Option.LaunchType == LaunchType.Standalone;
            }
        }

        public string ServerIP
        {
            get { return temporaryServerIP ?? appData.ServerIP; }
        }

        public int ServerPort
        {
            get { return temporaryServerIP != null ? temporaryServerPort : appData.ServerPort; }
        }

        public int RestApiPort
        {
            get
            {
                if (serverInfo != null && serverInfo.RestApiPort > 0)
                {
                    return serverInfo.RestApiPort;
                }
                if (ServerPort > 0)
                {
                    return ServerPort + 1;
                }
                return 0;
            }
        }

        #region HasUpdate変更通知プロパティ
        private bool _HasUpdate;

        // 更新チェックで更新が見つかっているか。基本設定の更新ボタンの強調表示に使う。
        public bool HasUpdate
        {
            get { return _HasUpdate; }
            private set
            {
                if (_HasUpdate == value)
                    return;
                _HasUpdate = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        public EndPoint LocalIP {
            get {
                return (Server as ServerConnection)?.LocalIP;
            }
        }

        public byte[] MacAddress { get { return serverInfo.MacAddress; } }

        public int[] PriorityList { get { return new int[]{ 1, 2, 3, 4, 5 }; } }

        public string[] AffinityList { get { return new string[] { "なし", "コア", "L2", "L3", "NUMA", "Group" }; } }

        public string[] ProcessPriorityList { get { return new string[] { "通常", "通常以下", "低" }; } }

        public string ServerHostName {
            get {
                if(serverInfo.HostName == null)
                {
                    return null;
                }
                if (Server is ServerConnection)
                {
                    return serverInfo.HostName + ":" + ServerPort;
                }
                return serverInfo.HostName;
            }
        }

        public string ServerVersion {
            get { return serverInfo.Version; }
        }
        
        // Theme preferences
        public string ThemePreference
        {
            get { return appData?.ThemePreference ?? "Auto"; }
            set
            {
                var val = string.IsNullOrEmpty(value) ? "Auto" : value;
                if (appData.ThemePreference == val)
                    return;
                appData.ThemePreference = val;
                RaisePropertyChanged();
                SaveAppData();
                ApplyTheme();
            }
        }

        // フォントサイズ設定
        public double AppFontSize
        {
            get { return (appData != null && appData.FontSize > 0) ? appData.FontSize : UIConstants.DefaultFontSize; }
            set
            {
                var v = (value <= 0) ? UIConstants.DefaultFontSize : value;
                if (appData.FontSize == v)
                    return;
                appData.FontSize = v;
                RaisePropertyChanged();
                SaveAppData();
                ApplyFontSize();
            }
        }
        public bool IsServerWindows => serverInfo.Platform == PlatformID.Win32NT.ToString();

        public bool IsServerLinux
        {
            get { return serverInfo.Platform == PlatformID.Unix.ToString(); }
        }

        public ObservableCollection<DisplayConsole> ConsoleList { get; } = new ObservableCollection<DisplayConsole>();

        #region CurrentLogFile変更通知プロパティ
        private string _CurrentLogFile = "ここに表示するにはログパネルの項目をダブルクリックしてください";
        private string pendingLogPathRequestId;

        public string CurrentLogFile
        {
            get
            { return _CurrentLogFile; }
            set
            { 
                if (_CurrentLogFile == value)
                    return;
                _CurrentLogFile = value;
                RaisePropertyChanged();
            }
        }
        #endregion
        
        #region LogItems変更通知プロパティ
        private ObservableCollection<LogItem> _LogItems = new ObservableCollection<LogItem>();

        public ObservableCollection<LogItem> LogItems
        {
            get
            { return _LogItems; }
            set
            { 
                if (_LogItems == value)
                    return;
                _LogItems = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region CheckLogItems変更通知プロパティ
        private ObservableCollection<CheckLogItem> _CheckLogItems = new ObservableCollection<CheckLogItem>();

        public ObservableCollection<CheckLogItem> CheckLogItems {
            get { return _CheckLogItems; }
            set {
                if (_CheckLogItems == value)
                    return;
                _CheckLogItems = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region QueueItems変更通知プロパティ
        private ObservableCollection<DisplayQueueItem> _QueueItems = new ObservableCollection<DisplayQueueItem>();

        public ObservableCollection<DisplayQueueItem> QueueItems
        {
            get
            { return _QueueItems; }
            set
            { 
                if (_QueueItems == value)
                    return;
                _QueueItems = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ProfileListView変更通知プロパティ
        public ObservableCollection<DisplayProfile> ProfileList { get; } = new ObservableCollection<DisplayProfile>();

        public ListCollectionView ProfileListView { get; }
        #endregion

        #region SelectedQueueItem変更通知プロパティ
        private object _SelectedQueueItem;

        public object SelectedQueueItem {
            get { return _SelectedQueueItem; }
            set { 
                if (_SelectedQueueItem == value)
                    return;
                _SelectedQueueItem = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AutoSelectList変更通知プロパティ
        public ObservableCollection<DisplayAutoSelect> AutoSelectList { get; } = new ObservableCollection<DisplayAutoSelect>();

        public ListCollectionView AutoSelectListView { get; }
        #endregion

        public CompositeCollection SelectableProfiles { get; } = new CompositeCollection();

        #region SelectedProfile変更通知プロパティ
        private DisplayProfile _SelectedProfile;

        public DisplayProfile SelectedProfile {
            get { return _SelectedProfile; }
            set {
                if (_SelectedProfile == value)
                    return;
                _SelectedProfile = value;
                _SelectedProfile?.UpdateWarningText();
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SelectedAutoSelect変更通知プロパティ
        private DisplayAutoSelect _SelectedAutoSelect;

        public DisplayAutoSelect SelectedAutoSelect
        {
            get { return _SelectedAutoSelect; }
            set
            {
                if (_SelectedAutoSelect == value)
                    return;
                _SelectedAutoSelect = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ServiceSettings変更通知プロパティ
        private ObservableCollection<DisplayService> _ServiceSettings = new ObservableCollection<DisplayService>();

        public ObservableCollection<DisplayService> ServiceSettings
        {
            get { return _ServiceSettings; }
            set { 
                if (_ServiceSettings == value)
                    return;
                _ServiceSettings = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region JlsCommandFiles変更通知プロパティ
        private List<string> _JlsCommandFiles;

        public List<string> JlsCommandFiles {
            get { return _JlsCommandFiles; }
            set { 
                if (_JlsCommandFiles == value)
                    return;
                _JlsCommandFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MainScriptFiles変更通知プロパティ
        private List<string> _MainScriptFiles;

        public List<string> MainScriptFiles {
            get { return _MainScriptFiles; }
            set { 
                if (_MainScriptFiles == value)
                    return;
                _MainScriptFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PostScriptFiles変更通知プロパティ
        private List<string> _PostScriptFiles;

        public List<string> PostScriptFiles {
            get { return _PostScriptFiles; }
            set { 
                if (_PostScriptFiles == value)
                    return;
                _PostScriptFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region AddQueueBatFiles変更通知プロパティ
        private List<string> _AddQueueBatFiles;

        public List<string> AddQueueBatFiles {
            get { return _AddQueueBatFiles; }
            set { 
                if (_AddQueueBatFiles == value)
                    return;
                _AddQueueBatFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PreBatFiles変更通知プロパティ
        private List<string> _PreBatFiles;

        public List<string> PreBatFiles {
            get { return _PreBatFiles; }
            set { 
                if (_PreBatFiles == value)
                    return;
                _PreBatFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PreEncodeBatFiles変更通知プロパティ
        private List<string> _PreEncodeBatFiles;

        public List<string> PreEncodeBatFiles
        {
            get { return _PreEncodeBatFiles; }
            set
            { 
                if (_PreEncodeBatFiles == value)
                    return;
                _PreEncodeBatFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region PostBatFiles変更通知プロパティ
        private List<string> _PostBatFiles;

        public List<string> PostBatFiles {
            get { return _PostBatFiles; }
            set { 
                if (_PostBatFiles == value)
                    return;
                _PostBatFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region QueueFinishBatFiles変更通知プロパティ
        private List<string> _QueueFinishBatFiles;

        public List<string> QueueFinishBatFiles {
            get { return _QueueFinishBatFiles; }
            set { 
                if (_QueueFinishBatFiles == value)
                    return;
                _QueueFinishBatFiles = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region CurrentOperationResult変更通知プロパティ
        private string _CurrentOperationResult;

        public string CurrentOperationResult
        {
            get
            { return _CurrentOperationResult; }
            set
            { 
                if (_CurrentOperationResult == value)
                    return;
                _CurrentOperationResult = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsCurrentResultFail変更通知プロパティ
        private bool _IsCurrentResultFail;

        public bool IsCurrentResultFail {
            get { return _IsCurrentResultFail; }
            set { 
                if (_IsCurrentResultFail == value)
                    return;
                _IsCurrentResultFail = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsPaused変更通知プロパティ
        public bool IsPaused
        {
            get { return state.Pause; }
            set
            { 
                if (state.Pause == value)
                    return;
                state.Pause = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsRunning変更通知プロパティ
        public bool IsRunning {
            get { return state.Running; }
            set { 
                if (state.Running == value)
                    return;
                state.Running = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsSuspended変更通知プロパティ
        public bool IsSuspended {
            get { return state.Suspend; }
            set { 
                if (state.Suspend == value)
                    return;
                state.Suspend = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsScheduledPaused変更通知プロパティ
        public bool IsScheduledPaused {
            get { return state.ScheduledPause; }
            set { 
                if (state.ScheduledPause == value)
                    return;
                state.ScheduledPause = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region IsScheduledSuspend変更通知プロパティ
        public bool IsScheduledSuspend {
            get { return state.ScheduledSuspend; }
            set { 
                if (state.ScheduledSuspend == value)
                    return;
                state.ScheduledSuspend = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ClientLog変更通知プロパティ
        private ObservableCollection<string> _ClientLog = new ObservableCollection<string>();

        public ObservableCollection<string> ClientLog
        {
            get
            { return _ClientLog; }
            set
            { 
                if (_ClientLog == value)
                    return;
                _ClientLog = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DiskFreeSpace変更通知プロパティ
        private List<DiskItem> _DiskFreeSpace = new List<DiskItem>();

        public List<DiskItem> DiskFreeSpace {
            get { return _DiskFreeSpace; }
            set { 
                if (_DiskFreeSpace == value)
                    return;
                _DiskFreeSpace = value;
                RaisePropertyChanged();
            }
        }
        #endregion
        
        #region TmpDiskSpaceGB変更通知プロパティ
        private int _TmpDiskSpaceGB = 500;

        public int TmpDiskSpaceGB {
            get { return _TmpDiskSpaceGB; }
            set { 
                if (_TmpDiskSpaceGB == value)
                    return;
                _TmpDiskSpaceGB = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region DrcsImageList変更通知プロパティ
        private ObservableCollection<DrcsImage> drcsImageList_ = new ObservableCollection<DrcsImage>();

        public ObservableCollection<DrcsImage> DrcsImageList
        {
            get { return drcsImageList_; }
            set
            {
                if (drcsImageList_ == value)
                    return;
                drcsImageList_ = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Setting変更通知プロパティ
        private DisplaySetting _Setting = new DisplaySetting() { Model = new Amatsukaze.Server.Setting() { NoActionExeList = new List<string>() } };

        public DisplaySetting Setting {
            get { return _Setting; }
            set { 
                if (_Setting == value)
                    return;
                // SettingのPropertyChangedも波及させる
                if (_Setting != null)
                    _Setting.PropertyChanged -= SettingChanged;
                _Setting = value;
                _Setting.IsServerLinux = IsServerLinux; // 明示的に更新する
                _Setting.PropertyChanged += SettingChanged;
                RaisePropertyChanged("CurrentClusters");
                RaisePropertyChanged();
                FinishActionList = _Setting.Model.EnableShutdownAction 
                    ? FinishActionListWithShutdown : FinishActionListNoShutdown;
            }
        }

        private void SettingChanged(object sender, PropertyChangedEventArgs args)
        {
            RaisePropertyChanged("Setting." + args.PropertyName);

            if(args.PropertyName == "AffinitySetting")
            {
                RaisePropertyChanged("CurrentClusters");
            }
        }
        #endregion

        #region UIState変更通知プロパティ
        private DisplayUIState _UIState = new DisplayUIState();

        public DisplayUIState UIState
        {
            get { return _UIState; }
            set
            {
                if (_UIState == value)
                    return;
                _UIState = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region MakeScriptData変更通知プロパティ
        private DisplayMakeScriptData _MakeScriptData = new DisplayMakeScriptData() { Model = new MakeScriptData() };

        public DisplayMakeScriptData MakeScriptData {
            get { return _MakeScriptData; }
            set { 
                if (_MakeScriptData == value)
                    return;
                _MakeScriptData = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region CpuClusters変更通知プロパティ
        private List<int> _AffinityClusters;

        public List<int> CpuClusters {
            get { return _AffinityClusters; }
            set {
                if (_AffinityClusters == value)
                    return;
                _AffinityClusters = value;
                RaisePropertyChanged();
                RaisePropertyChanged("CurrentClusters");
                RaisePropertyChanged(nameof(ServerCpuCoreCount));
            }
        }

        public int CurrentClusters {
            get {
                if(CpuClusters == null)
                {
                    return 0;
                }
                return CpuClusters[Setting.AffinitySetting];
            }
        }

        public int ServerCpuCoreCount
        {
            get
            {
                if (serverInfo?.LogicalProcessorCount > 0)
                {
                    return serverInfo.LogicalProcessorCount;
                }
                const int coreIndex = (int)ProcessGroupKind.Core;
                if (CpuClusters != null && CpuClusters.Count > coreIndex && CpuClusters[coreIndex] > 0)
                {
                    return CpuClusters[coreIndex];
                }
                return Math.Max(1, Environment.ProcessorCount);
            }
        }
        #endregion

        #region ProgressState変更通知プロパティ
        private TaskbarItemProgressState _ProgressState;

        public TaskbarItemProgressState ProgressState {
            get { return _ProgressState; }
            set { 
                if (_ProgressState == value)
                    return;
                _ProgressState = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region ProgressValue変更通知プロパティ
        private double _ProgressValue;

        public double ProgressValue {
            get { return _ProgressValue; }
            set { 
                if (_ProgressValue == value)
                    return;
                _ProgressValue = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region FinishSetting変更通知プロパティ
        private DisplayFinishSetting _FinishSetting;

        public DisplayFinishSetting FinishSetting {
            get { return _FinishSetting; }
            set { 
                if (_FinishSetting == value)
                    return;
                _FinishSetting = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SleepCancelData変更通知プロパティ
        private FinishSetting _SleepCancel = new FinishSetting();

        public FinishSetting SleepCancel {
            get { return _SleepCancel; }
            set { 
                if (_SleepCancel == value)
                    return;
                _SleepCancel = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region FinishActionList変更通知プロパティ
        private static string[] FinishActionListNone { get { return new string[] { "何もしない" }; } }
        private static string[] FinishActionListNoShutdown { get { return new string[] { "何もしない", "スリープ", "休止状態" }; } }
        private static string[] FinishActionListWithShutdown { get { return new string[] { "何もしない", "スリープ", "休止状態", "シャットダウン" }; } }
        private string[] _FinishActionList;

        public string[] FinishActionList {
            get { return (IsServerLinux) ? FinishActionListNone : _FinishActionList; }
            set { 
                if (_FinishActionList == value)
                    return;
                _FinishActionList = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        public SimpleDisplayConsole AddQueueConsole { get; private set; }

        public ClientModel()
        {
            Util.LogHandlers.Add(AddLog);

            AddLog("クライアント起動");

            // 生成スレッドに依存しないよう、UIのDispatcherを明示して紐付ける
            updateStatusTimer = new DispatcherTimer(DispatcherPriority.Normal,
                DispatcherHelper.UIDispatcher)
            {
                Interval = UpdateStatusRefreshInterval,
            };
            updateStatusTimer.Tick += UpdateStatusTimer_Tick;

            ProfileListView = new ListCollectionView(ProfileList);
            ProfileListView.SortDescriptions.Add(new SortDescription("SortKey", ListSortDirection.Ascending));
            ProfileListView.IsLiveSorting = true;
            AutoSelectListView = new ListCollectionView(AutoSelectList);
            AutoSelectListView.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Ascending));
            AutoSelectListView.IsLiveSorting = true;
            SelectableProfiles.Add(new CollectionContainer() { Collection = AutoSelectListView });
            SelectableProfiles.Add(new CollectionContainer() { Collection = ProfileListView });

            AddQueueConsole = new SimpleDisplayConsole(Setting);

            LoadAppData();
            if (App.Option.LaunchType == LaunchType.Client && !string.IsNullOrEmpty(App.Option.ServerIP))
            {
                temporaryServerIP = App.Option.ServerIP;
                temporaryServerPort = App.Option.ServerPort;
            }
            ApplyTheme();
            ApplyFontSize();
            requestLogoThread = RequestLogoThread();
        }

        private void StartUpdateStatusPolling()
        {
            _ = DispatcherHelper.UIDispatcher.InvokeAsync(() =>
            {
                if (disposedValue || RestApiPort <= 0)
                {
                    return;
                }
                updateStatusCatchUpRemaining = UpdateStatusCatchUpCount;
                updateStatusTimer.Interval = UpdateStatusCatchUpInterval;
                if (!updateStatusTimer.IsEnabled)
                {
                    updateStatusTimer.Start();
                }
                _ = RefreshUpdateStatusAsync();
            });
        }

        private async void UpdateStatusTimer_Tick(object sender, EventArgs e)
        {
            if (updateStatusCatchUpRemaining > 0)
            {
                updateStatusCatchUpRemaining--;
                if (updateStatusCatchUpRemaining == 0)
                {
                    updateStatusTimer.Interval = UpdateStatusRefreshInterval;
                }
            }
            await RefreshUpdateStatusAsync();
        }

        public void RequestUpdateStatusRefresh()
        {
            _ = DispatcherHelper.UIDispatcher.InvokeAsync(() =>
            {
                if (disposedValue || RestApiPort <= 0)
                {
                    return;
                }
                _ = RefreshUpdateStatusAsync();
            });
        }

        private async Task RefreshUpdateStatusAsync()
        {
            if (Interlocked.Exchange(ref updateStatusRefreshRunning, 1) != 0)
            {
                return;
            }
            try
            {
                var baseUrl = WebUILauncher.TryGetBaseUrl(this);
                if (baseUrl == null)
                {
                    if (!disposedValue) HasUpdate = false;
                    return;
                }
                using var client = new HttpClient { Timeout = UpdateStatusRequestTimeout };
                using var response = await client.GetAsync($"{baseUrl}/api/update/status");
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync();
                // Amatsukaze.Shared には Amatsukaze.Server と同名の型（ServerInfo等）があるため、
                // using は追加せず完全修飾で参照する
                var status = await JsonSerializer.DeserializeAsync<Amatsukaze.Shared.UpdateStatusView>(stream,
                    new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    });
                if (!disposedValue)
                {
                    HasUpdate = status != null &&
                        (status.HasUpdate || status.HasPendingSelfUpdate);
                }
            }
            catch
            {
                if (!disposedValue) HasUpdate = false;
            }
            finally
            {
                Interlocked.Exchange(ref updateStatusRefreshRunning, 0);
            }
        }

        #region IDisposable Support
        private bool disposedValue = false; // 重複する呼び出しを検出するには

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    // TODO: マネージ状態を破棄します (マネージ オブジェクト)。
                    requestLogoQ.Complete();
                    updateStatusTimer.Stop();

                    if (Server is ServerAdapter)
                    {
                        (Server as ServerAdapter).Server.Dispose();
                    }

                    if(lockFile != null)
                    {
                        lockFile.Dispose();
                        lockFile = null;
                    }
                }

                // TODO: アンマネージ リソース (アンマネージ オブジェクト) を解放し、下のファイナライザーをオーバーライドします。
                // TODO: 大きなフィールドを null に設定します。

                disposedValue = true;
            }
        }

        // TODO: 上の Dispose(bool disposing) にアンマネージ リソースを解放するコードが含まれる場合にのみ、ファイナライザーをオーバーライドします。
        // ~ClientModel() {
        //   // このコードを変更しないでください。クリーンアップ コードを上の Dispose(bool disposing) に記述します。
        //   Dispose(false);
        // }

        // このコードは、破棄可能なパターンを正しく実装できるように追加されました。
        public void Dispose()
        {
            // このコードを変更しないでください。クリーンアップ コードを上の Dispose(bool disposing) に記述します。
            Dispose(true);
            // TODO: 上のファイナライザーがオーバーライドされる場合は、次の行のコメントを解除してください。
            // GC.SuppressFinalize(this);
        }
        #endregion

        public void RestoreWindowPlacement(Window w)
        {
            if(appData.windowPlacement != null)
            {
                try
                {
                    // まずJSONとしてデシリアライズを試みる
                    var stream = new MemoryStream(appData.windowPlacement);
                    var options = new JsonSerializerOptions
                    {
                        IncludeFields = true,
                    };
                    var placement = JsonSerializer.Deserialize<Lib.WINDOWPLACEMENT>(stream, options);
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                    Lib.SystemUtility.SetWindowPlacement(hwnd, ref placement);
                }
                catch (JsonException)
                {
                    // JSONデシリアライズに失敗した場合、古いバイナリ形式として処理
                    var stream = new MemoryStream(appData.windowPlacement);
                    using (var reader = new BinaryReader(stream))
                    {
                        var placement = new Lib.WINDOWPLACEMENT();
                        placement.length = reader.ReadInt32();
                        placement.flags = reader.ReadInt32();
                        placement.showCmd = (Lib.SW)reader.ReadInt32();
                        
                        // POINT構造体の読み込み
                        var minX = reader.ReadInt32();
                        var minY = reader.ReadInt32();
                        placement.minPosition = new Lib.POINT(minX, minY);
                        
                        // POINT構造体の読み込み
                        var maxX = reader.ReadInt32();
                        var maxY = reader.ReadInt32();
                        placement.maxPosition = new Lib.POINT(maxX, maxY);
                        
                        // RECT構造体の読み込み
                        var left = reader.ReadInt32();
                        var top = reader.ReadInt32();
                        var right = reader.ReadInt32();
                        var bottom = reader.ReadInt32();
                        placement.normalPosition = new Lib.RECT(left, top, right, bottom);
                        
                        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                        Lib.SystemUtility.SetWindowPlacement(hwnd, ref placement);
                    }
                    
                    // 次回からJSON形式で保存するために、現在のウィンドウ位置を保存
                    SaveWindowPlacement(w);
                }
            }
        }

        public void SaveWindowPlacement(Window w)
        {
            Lib.WINDOWPLACEMENT placement;
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            Lib.SystemUtility.GetWindowPlacement(hwnd, out placement);
            var stream = new MemoryStream();
            var options = new JsonSerializerOptions
            {
                IncludeFields = true,
            };
            JsonSerializer.Serialize(stream, placement, options);
            appData.windowPlacement = stream.ToArray();
            SaveAppData();
        }

        private async Task RequestLogoThread()
        {
            try
            {
                while (await requestLogoQ.OutputAvailableAsync())
                {
                    var file = await requestLogoQ.ReceiveAsync();
                    await Server?.RequestLogoData(file);
                }
            }
            catch (Exception exception)
            {
                await OnOperationResult(new OperationResult()
                {
                    IsFailed = true,
                    Message = "RequestLogoThreadがエラー終了しました: " + exception.Message,
                    StackTrace = exception.StackTrace
                });
            }
        }

        public void RequestLogoData(string file)
        {
            requestLogoQ.Post(file);
        }

        private Task UpdateService(int serviceId)
        {
            var service = _ServiceSettings
                .FirstOrDefault(s => s.Data.ServiceId == serviceId);
            if (service != null)
            {
                return Server?.SetServiceSetting(new ServiceSettingUpdate() {
                    Type = ServiceSettingUpdateType.Update,
                    ServiceId = service.Data.ServiceId,
                    Data = service.Data
                });
            }
            return Task.FromResult(0);
        }

        public Task UpdateLogo(DisplayLogo logo)
        {
            return UpdateService(logo.Setting.ServiceId);
        }

        public Task RemoveLogo(DisplayLogo logo)
        {
            var service = _ServiceSettings
                .FirstOrDefault(s => s.Data.ServiceId == logo.Setting.ServiceId);
            if (service != null)
            {
                int index = service.Data.LogoSettings.IndexOf(logo.Setting);
                if (index != -1)
                {
                    return Server?.SetServiceSetting(new ServiceSettingUpdate() {
                        Type = ServiceSettingUpdateType.RemoveLogo,
                        ServiceId = logo.Setting.ServiceId,
                        RemoveLogoIndex = index
                    });
                }
            }
            return Task.FromResult(0);
        }

        public Task UpdateService(DisplayService service)
        {
            return UpdateService(service.Data.ServiceId);
        }

        private void ConsoleText_TextChanged()
        {
            RaisePropertyChanged("ConsoleText");
        }

        /// <summary>
        /// 非UIスレッドからの呼び出しをUIスレッドにディスパッチする。
        /// ディスパッチした場合はtrueを返す。
        /// </summary>
        private bool DispatchIfRequired(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(action);
                return true;
            }
            return false;
        }

		private void AddLog(string text)
		{
			var formatted = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + " " + text;
			void update()
			{
				if (ClientLog.Count > 400)
				{
					ClientLog.RemoveAt(0);
				}
				ClientLog.Add(formatted);
			}
			if (DispatchIfRequired(() => update()))
				return;
			update();
		}

        private async Task<EncodeServer> MakeEncodeServer()
        {
            var serverPort = appData?.ServerPort > 0 ? appData.ServerPort : ServerSupport.DEFAULT_PORT;
            var server = new EncodeServer(serverPort, new ClientAdapter(this), null);
            server.PreferredRestPort = appData?.RestApiPort ?? 0;
            try
            {
                await server.Init();
                SaveRestPortIfChanged(server);
                return server;
            }
            catch
            {
                server.Dispose();
                throw;
            }
        }

        private void SaveRestPortIfChanged(EncodeServer server)
        {
            var actual = server.ActualRestApiPort;
            if (actual <= 0 || appData == null || appData.RestApiPort == actual)
            {
                return;
            }
            appData.RestApiPort = actual;
            SaveAppData();
        }

        public async Task Start()
        {
            if (App.Option.LaunchType == LaunchType.Standalone)
            {
                lockFile = ServerSupport.GetLock(ServerInstanceKind.Standalone, ServerPort);
                Server = new ServerAdapter(await MakeEncodeServer());
                await Server.RefreshRequest();
            }
            else
            {
                var connection = new ServerConnection(this, AskServerAddress);
                Server = connection;
                CommTask = connection.Start();
            }
        }

        public void SetServerAddress(string serverIp, int port)
        {
            temporaryServerIP = null;
            appData.ServerIP = serverIp;
            appData.ServerPort = port;
            if (Server is ServerConnection)
            {
                (Server as ServerConnection).SetServerAddress(serverIp, port);
            }
        }

        public void Reconnect()
        {
            if (Server is ServerConnection)
            {
                (Server as ServerConnection).Reconnect();
            }

            // データ初期化
            drcsImageList_.Clear();
            ConsoleList.Clear();
            _LogItems.Clear();
            _CheckLogItems.Clear();
            _QueueItems.Clear();
            ProfileList.Clear();
            AutoSelectList.Clear();
        }

        public void Finish()
        {
            FinishRequested?.Invoke();
        }

        private bool firstAsked = true;
        private async Task AskServerAddress(string reason)
        {
            if (firstAsked)
            {
                (Server as ServerConnection).SetServerAddress(ServerIP, ServerPort);
                firstAsked = false;
            }
            else
            {
                await ServerAddressRequired(this, reason);
                SaveAppData();
            }
        }

        private string GetSettingFilePath()
        {
            return Path.Combine("config", "AmatsukazeClient.xml");
        }

        private void LoadAppData()
        {
            string path = GetSettingFilePath();
            if (File.Exists(path) == false)
            {
                appData = new ClientData();
                appData.ServerIP = "localhost";
                appData.ServerPort = ServerSupport.DEFAULT_PORT;
                appData.ThemePreference = "Auto";
                appData.FontSize = UIConstants.DefaultFontSize;
                return;
            }
            using (FileStream fs = new FileStream(path, FileMode.Open))
            {
                var s = new DataContractSerializer(typeof(ClientData));
                appData = (ClientData)s.ReadObject(fs);
                if (string.IsNullOrEmpty(appData.ThemePreference))
                {
                    appData.ThemePreference = "Auto";
                }
                if (appData.FontSize <= 0)
                {
                    appData.FontSize = UIConstants.DefaultFontSize;
                }
            }
        }

        private void SaveAppData()
        {
            string path = GetSettingFilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (FileStream fs = new FileStream(path, FileMode.Create))
            {
                var s = new DataContractSerializer(typeof(ClientData));
                s.WriteObject(fs, appData);
            }
        }

        public Task SendSetting()
        {
            return Server?.SetCommonData(new CommonData() { Setting = Setting.Model });
        }

        public void SetThemePreference(string preference)
        {
            appData.ThemePreference = preference; // "Auto", "Standard", "Light", "Dark"
            SaveAppData();
            ApplyTheme();
        }

        private void ApplyTheme()
        {
            // Ensure Fluent resources are present (App.xaml merges them)
            // Map preference to ThemeMode
            var pref = appData?.ThemePreference ?? "Auto";
            System.Windows.ThemeMode mode;
            switch (pref)
            {
                case "Standard":
                    mode = System.Windows.ThemeMode.None;
                    break;
                case "Light":
                    mode = System.Windows.ThemeMode.Light;
                    break;
                case "Dark":
                    mode = System.Windows.ThemeMode.Dark;
                    break;
                case "Auto":
                default:
                    // OSのアプリテーマに追随（Light/Dark）
                    var appsUseLight = GetWindowsAppsUseLightTheme();
                    mode = appsUseLight ? System.Windows.ThemeMode.None : System.Windows.ThemeMode.Dark;
                    break;
            }
            if (Application.Current != null)
            {
                Application.Current.ThemeMode = mode;
                UpdateThemeResources(mode, pref);
            }
        }

        private void ApplyFontSize()
        {
            if (Application.Current == null) return;
            double size = (appData != null && appData.FontSize > 0) ? appData.FontSize : UIConstants.DefaultFontSize;
            Application.Current.Resources["AMT.FontSize"] = size;
        }

        // テーマ共通ブラシ(AMT.*)を ThemeMode/Preference に応じて更新
        private static void UpdateThemeResources(System.Windows.ThemeMode mode, string pref)
        {
            var rd = Application.Current?.Resources;
            if (rd == null) return;

            // 基本色: 標準は従来配色、Light/DarkはFluent準拠気味
            bool isDark = mode == System.Windows.ThemeMode.Dark;
            // 「自動」かつ OS がライトのときも ThemeMode.None になるため、
            // その場合は従来の「標準」扱いにする
            bool isStandard = mode == System.Windows.ThemeMode.None;
            // XAML側のDataTriggerで参照するテーマ種別フラグ
            rd["AMT.IsStandardTheme"] = isStandard;
            rd["AMT.IsDarkTheme"] = isDark;

            Color bg = isDark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xFF, 0xFF, 0xFF);
            Color fg = isDark ? Color.FromRgb(0xEE, 0xEE, 0xEE) : Color.FromRgb(0x00, 0x00, 0x00);
            Color border = isDark ? Color.FromRgb(0x5A, 0x5A, 0x5A) : Color.FromRgb(0xAB, 0xAD, 0xB3);
            Color light = isDark ? Color.FromRgb(0x38, 0x38, 0x38) : Color.FromRgb(0xE5, 0xE5, 0xE5);
            Color dark = isDark ? Color.FromRgb(0x30, 0x30, 0x30) : Color.FromRgb(0xCF, 0xCF, 0xCF);
            Color popup = bg;
            Color header = isStandard ? Color.FromRgb(0xF0, 0xFF, 0xFF) : (isDark ? Color.FromRgb(0x2A, 0x2A, 0x2A) : Color.FromRgb(0xF6, 0xF6, 0xF6));
            Color selection = isStandard ? Color.FromRgb(0xDA, 0x9E, 0xDA) : (isDark ? Color.FromRgb(0x33, 0x66, 0x99) : Color.FromRgb(0x2B, 0x88, 0xF7));
            Color selectionFg = isStandard ? Color.FromRgb(0x00, 0x00, 0x00) : (isDark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0xFF, 0xFF, 0xFF));

            Color bgBase = isStandard ? Color.FromRgb(0xFF, 0xFF, 0xFF) : (isDark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF2, 0xF2, 0xF2));

            // アクセント: 標準では無効（従来配色を保つ）、Light/DarkではOSアクセント
            Brush accentBrush = isStandard
                ? new SolidColorBrush(Color.FromRgb(0x56, 0x9D, 0xE5))
                : (Brush)SystemParameters.WindowGlassBrush ?? SystemColors.AccentColorBrush;

            rd["AMT.BackgroundBaseBrush"] = new SolidColorBrush(bgBase);
            rd["AMT.ControlBackgroundBrush"] = new SolidColorBrush(bg);
            rd["AMT.ControlForegroundBrush"] = new SolidColorBrush(fg);
            rd["AMT.BorderBrush"] = new SolidColorBrush(border);
            rd["AMT.ControlLightBrush"] = new SolidColorBrush(light);
            rd["AMT.ControlDarkBrush"] = new SolidColorBrush(dark);
            rd["AMT.PopupBackgroundBrush"] = new SolidColorBrush(popup);
            rd["AMT.HeaderBackgroundBrush"] = new SolidColorBrush(header);
            rd["AMT.SelectionBrush"] = new SolidColorBrush(selection);
            rd["AMT.SelectionForegroundBrush"] = new SolidColorBrush(selectionFg);
            rd["AMT.DisabledForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
            rd["AMT.UpdateAttentionForegroundBrush"] = new SolidColorBrush(isDark ? Color.FromRgb(0xFF, 0x9A, 0xA2) : Color.FromRgb(0xB4, 0x23, 0x18));
            rd["AMT.AccentBrush"] = accentBrush;

            // 挿入インジケータ(ドラッグ時の挿入線)の色
            // 標準: 黒 / ライト: 黒に近い灰色 / ダーク: 明るめの灰色
            Color insertIndicator = isStandard
                ? Color.FromRgb(0x00, 0x00, 0x00)
                : (isDark ? Color.FromRgb(0xDD, 0xDD, 0xDD) : Color.FromRgb(0x33, 0x33, 0x33));
            rd["AMT.InsertIndicatorBrush"] = new SolidColorBrush(insertIndicator);

            // GridSplitter の色（ライト/ダークで見やすいトーンに調整）
            // 標準: 既存コントロールダーク/ライトに近い中間色
            // ダーク: 明度を抑えた中間グレー + ホバー時はやや明るく
            // ライト: 既存と同等の中間色 + ホバー時は少し濃く
            Color splitter = isStandard
                ? Color.FromRgb(0xCF, 0xCF, 0xCF)
                : (isDark ? Color.FromRgb(0x55, 0x55, 0x55) : Color.FromRgb(0xC8, 0xC8, 0xC8));
            Color splitterHover = isStandard
                ? Color.FromRgb(0xAA, 0xAA, 0xAA)
                : (isDark ? Color.FromRgb(0x77, 0x77, 0x77) : Color.FromRgb(0x9E, 0x9E, 0x9E));
            rd["AMT.SplitterBrush"] = new SolidColorBrush(splitter);
            rd["AMT.SplitterHoverBrush"] = new SolidColorBrush(splitterHover);

            // チェック・解析の完了色は標準とライトで共通。文字色は通常の完了と同じ。
            rd["AMT.StateCheckCompleteBackgroundBrush"] = new SolidColorBrush(isDark ? Color.FromRgb(0x35, 0x5E, 0x83) : Color.FromRgb(0xD5, 0xE8, 0xFF));
            rd["AMT.StateCmAnalysisCompleteBackgroundBrush"] = new SolidColorBrush(isDark ? Color.FromRgb(0x51, 0x48, 0x81) : Color.FromRgb(0xC8, 0xC3, 0xFF));

            // Queue 状態色
            if (isStandard)
            {
                rd["AMT.StateCompleteBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0xA0, 0xFF, 0xFF));
                rd["AMT.StateCompleteForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
                rd["AMT.StateEncodingBackgroundBrush"] = new SolidColorBrush(Colors.Green);
                rd["AMT.StateEncodingForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
                rd["AMT.StateErrorBackgroundBrush"] = new SolidColorBrush(Colors.Red);
                rd["AMT.StateErrorForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
                rd["AMT.StatePendingBackgroundBrush"] = new SolidColorBrush(Colors.Yellow);
                rd["AMT.StatePendingForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
                rd["AMT.StateCanceledForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0));
            }
            else if (isDark)
            {
                rd["AMT.StateCompleteBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0x12, 0x3F, 0x5E));
                rd["AMT.StateCompleteForegroundBrush"] = new SolidColorBrush(Colors.White);
                rd["AMT.StateEncodingBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0x2E, 0x8B, 0x57));
                rd["AMT.StateEncodingForegroundBrush"] = new SolidColorBrush(Colors.White);
                rd["AMT.StateErrorBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0x88, 0x11, 0x00));
                rd["AMT.StateErrorForegroundBrush"] = new SolidColorBrush(Colors.White);
                rd["AMT.StatePendingBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0xB8, 0x86, 0x0B));
                rd["AMT.StatePendingForegroundBrush"] = new SolidColorBrush(Colors.White);
                rd["AMT.StateCanceledForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x69, 0x69, 0x69));
            }
            else
            {
                // Light
                rd["AMT.StateCompleteBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0xA0, 0xFF, 0xFF));
                rd["AMT.StateCompleteForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
                rd["AMT.StateEncodingBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0x98, 0xFB, 0x98));
                rd["AMT.StateEncodingForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
                rd["AMT.StateErrorBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0xFF, 0x63, 0x47));
                rd["AMT.StateErrorForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
                rd["AMT.StatePendingBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0x9D));
                rd["AMT.StatePendingForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00));
                rd["AMT.StateCanceledForegroundBrush"] = new SolidColorBrush(Color.FromRgb(0x69, 0x69, 0x69));
            }
        }

        private static bool GetWindowsAppsUseLightTheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize"))
                {
                    if (key != null)
                    {
                        var value = key.GetValue("AppsUseLightTheme");
                        if (value is int i)
                        {
                            return i != 0;
                        }
                    }
                }
            }
            catch { }
            return true; // default to light
        }

        public Task SendMakeScriptData()
        {
            MakeScriptData.Model.Profile = DisplayProfile.GetProfileName(MakeScriptData.SelectedProfile);
            return Server?.SetCommonData(new CommonData() { MakeScriptData = MakeScriptData.Model });
        }

        public Task AddProfile(ProfileSetting profile)
        {
            currentNewProfile = profile.Name;
            return Server?.SetProfile(new ProfileUpdate()
            {
                Type = UpdateType.Add,
                Profile = profile
            });
        }

        public Task UpdateProfile(ProfileSetting profile)
        {
            return Server?.SetProfile(new ProfileUpdate() {
                Type = UpdateType.Update, Profile = profile
            });
        }

        public Task RemoveProfile(ProfileSetting profile)
        {
            return Server?.SetProfile(new ProfileUpdate()
            {
                Type = UpdateType.Remove,
                Profile = profile
            });
        }

        public Task AddAutoSelect(AutoSelectProfile profile)
        {
            currentNewAutoSelect = profile.Name;
            return Server?.SetAutoSelect(new AutoSelectUpdate()
            {
                Type = UpdateType.Add,
                Profile = profile
            });
        }

        public Task UpdateAutoSelect(AutoSelectProfile profile)
        {
            return Server?.SetAutoSelect(new AutoSelectUpdate()
            {
                Type = UpdateType.Update,
                Profile = profile
            });
        }

        public Task RemoveAutoSelect(AutoSelectProfile profile)
        {
            return Server?.SetAutoSelect(new AutoSelectUpdate()
            {
                Type = UpdateType.Remove,
                Profile = profile
            });
        }

        public Task SendLogoFile(LogoFileData logoFile)
        {
            return Server?.SendLogoFile(logoFile);
        }

        public Task SendFinishSetting()
        {
            return Server?.SetCommonData(new CommonData()
            {
                FinishSetting = FinishSetting.Data
            });
        }

        public void ExportLogCSV(Stream fs)
        {
            var sw = new StreamWriter(fs, Encoding.UTF8);
            var sb = new StringBuilder();
            var header = new string[] {
                "結果",
                "メッセージ",
                "入力ファイル",
                "出力ファイル",
                "出力ファイル数",
                "エンコード開始",
                "エンコード終了",
                "エンコード時間（秒）",
                "入力ファイル時間（秒）",
                "出力ファイル時間（秒）",
                "インシデント数",
                "入力ファイルサイズ",
                "中間ファイルサイズ",
                "出力ファイルサイズ",
                "圧縮率（％）",
                "入力音声フレーム",
                "出力音声フレーム",
                "ユニーク出力音声フレーム",
                "未出力音声割合(%)",
                "平均音ズレ(ms)",
                "最大音ズレ(ms)",
                "最大音ズレ位置(ms)"
            };
            sw.WriteLine(string.Join(",", header));

            foreach (var item in LogItems.Reverse())
            {
                var row = new string[] {
                    item.Success ? ((item.Incident > 0) ? "△" : "〇") : "×",
                    item.Reason,
                    item.SrcPath,
                    (item.OutPath != null) ? string.Join(":", item.OutPath) : "-",
                    (item.OutPath?.Count ?? 0).ToString(),
                    item.DisplayEncodeStart,
                    item.DisplayEncodeFinish,
                    (item.EncodeFinishDate - item.EncodeStartDate).TotalSeconds.ToString(),
                    item.SrcVideoDuration.TotalSeconds.ToString(),
                    item.OutVideoDuration.TotalSeconds.ToString(),
                    item.Incident.ToString(),
                    item.SrcFileSize.ToString(),
                    item.IntVideoFileSize.ToString(),
                    item.OutFileSize.ToString(),
                    item.DisplayCompressionRate,
                    item.AudioDiff?.TotalSrcFrames.ToString() ?? "",
                    item.AudioDiff?.TotalOutFrames.ToString() ?? "",
                    item.AudioDiff?.TotalOutUniqueFrames.ToString() ?? "",
                    item.AudioDiff?.NotIncludedPer.ToString() ?? "",
                    item.AudioDiff?.AvgDiff.ToString() ?? "",
                    item.AudioDiff?.MaxDiff.ToString() ?? "",
                    item.AudioDiff?.MaxDiffPos.ToString() ?? ""
                };
                sw.WriteLine(string.Join(",", row));
            }
            sw.Flush();
        }

        private void PlaySound(string name)
        {
            Util.PlayRandomSound(Path.Combine("sound", name));
        }

        public Task OnUIData(UIData data)
        {
            if (DispatchIfRequired(() => OnUIData(data)))
                return Task.FromResult(0);
            TraceReceive(
                "UIData",
                data == null
                    ? "null"
                    : $"StateChange={data.StateChangeEvent?.ToString() ?? "none"}, QueueItems={data.QueueData?.Items?.Count ?? 0}, LogItems={data.LogData?.Items?.Count ?? 0}, ConsoleLines={data.ConsoleData?.text?.Count ?? 0}");
            if (data.State != null)
            {
                IsPaused = data.State.Pause;
                IsSuspended = data.State.Suspend;
                IsRunning = data.State.Running;
                IsScheduledPaused = data.State.ScheduledPause;
                IsScheduledSuspend = data.State.ScheduledSuspend;
                ProgressState = IsRunning ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.None;
                ProgressValue = data.State.Progress;

                for (int i = 0; i < data.State.EncoderSuspended.Length; i++)
                {
                    if (i < ConsoleList.Count)
                    {
                        ConsoleList[i].IsSuspended = data.State.EncoderSuspended[i];
                    }
                }
            }
            if (data.QueueData != null)
            {
                if(QueueItems.Count != data.QueueData.Items.Count)
                {
                    QueueItems.Clear();
                    data.QueueData.Items.ForEach(
                        item => QueueItems.Add(new DisplayQueueItem() { Parent = this, Model = item }));
                }
                else
                {
                    QueueItems.Zip(data.QueueData.Items, (dispItem, item) => dispItem.Model = item);
                }
            }
            if(data.QueueUpdate != null)
            {
                var update = data.QueueUpdate;
                var item = QueueItems.FirstOrDefault(f => f.Model.Id == update.Item.Id);
                if (update.Type == UpdateType.Remove)
                {
                    if (item != null)
                    {
                        QueueItems.Remove(item);
                    }
                }
                else if(update.Type == UpdateType.Move)
                {
                    if (item != null && update.Position < QueueItems.Count)
                    {
                        QueueItems.Move(QueueItems.IndexOf(item), update.Position);
                        SelectedQueueItem = QueueItems[update.Position];
                    }
                }
                else
                {
                    // Add, Updte
                    if(item != null)
                    {
                        item.Model = update.Item;
                    }
                    else
                    {
                        QueueItems.Add(new DisplayQueueItem() { Parent = this, Model = update.Item });
                    }
                }
            }
            if(data.LogData != null)
            {
                LogItems.Clear();
                var logItems = data.LogData.Items ?? new List<LogItem>();
                foreach (var item in logItems.Reverse<LogItem>())
                {
                    LogItems.Add(item);
                }
            }
            if(data.LogItem != null)
            {
                LogItems.Insert(0, data.LogItem);
            }
            if(data.CheckLogData != null)
            {
                CheckLogItems.Clear();
                var checkItems = data.CheckLogData.Items ?? new List<CheckLogItem>();
                foreach (var item in checkItems.Reverse<CheckLogItem>())
                {
                    CheckLogItems.Add(item);
                }
            }
            if(data.CheckLogItem != null)
            {
                CheckLogItems.Insert(0, data.CheckLogItem);
            }
            if(data.ConsoleData != null)
            {
                if(data.ConsoleData.index == -1)
                {
                    // キュー追加コンソール
                    AddQueueConsole.SetTextLines(data.ConsoleData.text);
                }
                else
                {
                    ensureConsoleNum(data.ConsoleData.index);
                    ConsoleList[data.ConsoleData.index].SetTextLines(data.ConsoleData.text);
                }
            }
            if(data.EncodeState != null)
            {
                ensureConsoleNum(data.EncodeState.ConsoleId);
                var console = ConsoleList[data.EncodeState.ConsoleId];
                console.Phase = data.EncodeState.Phase;
                console.Resource = data.EncodeState.Resource;
            }
            if(data.SleepCancel != null)
            {
                SleepCancel = data.SleepCancel;
            }
            if(data.StateChangeEvent != null)
            {
                switch(data.StateChangeEvent)
                {
                    case StateChangeEvent.WorkersStarted:
                        PlaySound("start");
                        break;
                    case StateChangeEvent.WorkersFinished:
                        PlaySound("complete");
                        break;
                    case StateChangeEvent.EncodeSucceeded:
                        PlaySound("succeeded");
                        break;
                    case StateChangeEvent.EncodeFailed:
                        PlaySound("failed");
                        break;
                }
            }
            return Task.FromResult(0);
        }

        public Task OnCommonData(CommonData data)
        {
            if (DispatchIfRequired(() => OnCommonData(data)))
                return Task.FromResult(0);
            TraceReceive(
                "CommonData",
                data == null ? "null" : $"Setting={(data.Setting != null ? "yes" : "no")}, JlsFiles={data.JlsCommandFiles?.Count ?? 0}, Disks={data.Disks?.Count ?? 0}");
            if(data.Setting != null)
            {
                Setting = new DisplaySetting() { Model = data.Setting };
                Setting.Refresh();
            }
            if (data.UIState != null)
            {
                UIState = new DisplayUIState() { Model = data.UIState };
            }
            if(data.MakeScriptData != null)
            {
                MakeScriptData = new DisplayMakeScriptData()
                {
                    SelectedProfile = ProfileList.FirstOrDefault(
                        s => s.Data.Name == data.MakeScriptData.Profile),
                    Model = data.MakeScriptData
                };
                if(MakeScriptData.Priority == 0)
                {
                    MakeScriptData.Priority = 3;
                }
            }
            if(data.JlsCommandFiles != null)
            {
                JlsCommandFiles = data.JlsCommandFiles;
            }
            if(data.MainScriptFiles != null)
            {
                MainScriptFiles = new string[] { "フィルタなし" }.Concat(data.MainScriptFiles).ToList();
            }
            if (data.PostScriptFiles != null)
            {
                PostScriptFiles = new string[] { "フィルタなし" }.Concat(data.PostScriptFiles).ToList();
            }
            if(data.Disks != null)
            {
                DiskFreeSpace = data.Disks;

                // 一時フォルダの容量があれば更新
                if (Setting.WorkPath != null)
                {
                    var diskItem = data.Disks.Find(item => Setting.WorkPath.StartsWith(item.Path));
                    if (diskItem != null)
                    {
                        TmpDiskSpaceGB = (int)(diskItem.Capacity / (1024 * 1024 * 1024L));
                    }
                }
            }
            if(data.CpuClusters != null)
            {
                CpuClusters = data.CpuClusters;
            }
            if(data.ServerInfo != null)
            {
                serverInfo = data.ServerInfo;
                RaisePropertyChanged("ServerHostName");
                RaisePropertyChanged("ServerVersion");
                RaisePropertyChanged(nameof(RestApiPort));
                RaisePropertyChanged("IsServerLinux");
                RaisePropertyChanged(nameof(IsServerWindows));
                RaisePropertyChanged("FinishActionList");
                RaisePropertyChanged(nameof(ServerCpuCoreCount));
                _Setting.IsServerLinux = IsServerLinux;
                StartUpdateStatusPolling();
            }
            if (data.AddQueueBatFiles != null)
            {
                AddQueueBatFiles = new string[] { "なし" }.Concat(data.AddQueueBatFiles).ToList();
            }
            if (data.PreBatFiles != null)
            {
                PreBatFiles = new string[] { "なし" }.Concat(data.PreBatFiles).ToList();
            }
            if (data.PreEncodeBatFiles != null)
            {
                PreEncodeBatFiles = new string[] { "なし" }.Concat(data.PreEncodeBatFiles).ToList();
            }
            if (data.PostBatFiles != null)
            {
                PostBatFiles = new string[] { "なし" }.Concat(data.PostBatFiles).ToList();
            }
            if (data.QueueFinishBatFiles != null)
            {
                QueueFinishBatFiles = new string[] { "なし" }.Concat(data.QueueFinishBatFiles).ToList();
            }
            if (data.FinishSetting != null)
            {
                FinishSetting = new DisplayFinishSetting() { Model = this, Data = data.FinishSetting };
            }
            return Task.FromResult(0);
        }

        private void ensureConsoleNum(int index)
        {
            int numRequire = index + 1;
            while (ConsoleList.Count < numRequire)
            {
                ConsoleList.Add(new DisplayConsole(Setting) { Id = ConsoleList.Count + 1 });
            }
        }

        public Task OnConsoleUpdate(ConsoleUpdate update)
        {
            if (DispatchIfRequired(() => OnConsoleUpdate(update)))
                return Task.FromResult(0);
            byte[] convertedData = Util.ConvertEncoding(update.data, Encoding.GetEncoding(serverInfo.CharSet), Util.AmatsukazeDefaultEncoding);
            if(update.index == -1)
            {
                // キュー追加コンソール
                AddQueueConsole.AddBytes(convertedData, 0, convertedData.Length);
            }
            else
            {
                ensureConsoleNum(update.index);
                ConsoleList[update.index].AddBytes(convertedData, 0, convertedData.Length);
            }
            return Task.FromResult(0);
        }

        public Task OnEncodeState(EncodeState state)
        {
            if (DispatchIfRequired(() => OnEncodeState(state)))
                return Task.FromResult(0);
            ensureConsoleNum(state.ConsoleId);
            var console = ConsoleList[state.ConsoleId];
            console.Phase = state.Phase;
            console.Resource = state.Resource;
            return Task.FromResult(0);
        }

        public Task OnLogFile(string str)
        {
            CurrentLogFile = str;
            return Task.FromResult(0);
        }

        public Task RequestLogFilePath(LogFileRequest request)
        {
            if (request == null || Server == null)
            {
                return Task.FromResult(0);
            }
            pendingLogPathRequestId = Guid.NewGuid().ToString("N");
            request.RequestId = pendingLogPathRequestId;
            return Server.RequestLogFilePath(request);
        }

        public Task OnLogFilePath(LogFilePathResponse response)
        {
            if (DispatchIfRequired(() => OnLogFilePath(response)))
            {
                return Task.FromResult(0);
            }
            if (response == null || response.RequestId != pendingLogPathRequestId)
            {
                return Task.FromResult(0);
            }
            pendingLogPathRequestId = null;
            if (string.IsNullOrEmpty(response.Path) == false)
            {
                App.SetClipboardText(response.Path);
            }
            return Task.FromResult(0);
        }

        public Task OnOperationResult(OperationResult result)
        {
            if (DispatchIfRequired(() => OnOperationResult(result)))
                return Task.FromResult(0);
            IsCurrentResultFail = result.IsFailed;
            CurrentOperationResult = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + " " + result.Message;
            AddLog(result.Message);
            if(result.StackTrace != null)
            {
                AddLog(result.StackTrace);
            }
            return Task.FromResult(0);
        }

        public Task OnServiceSetting(ServiceSettingUpdate update)
        {
            if (DispatchIfRequired(() => OnServiceSetting(update)))
                return Task.FromResult(0);
            TraceReceive(
                "ServiceSetting",
                update == null ? "null" : $"Type={update.Type}, ServiceId={update.ServiceId}");
            if(update.Type == ServiceSettingUpdateType.Clear)
            {
                _ServiceSettings.Clear();
                return Task.FromResult(0);
            }
            for(int i = 0; i < _ServiceSettings.Count; i++)
            {
                if(_ServiceSettings[i].Data.ServiceId == update.ServiceId)
                {
                    if (update.Type == ServiceSettingUpdateType.Update)
                    {
                        _ServiceSettings[i].Data = update.Data;
                    }
                    else if(update.Type == ServiceSettingUpdateType.Remove)
                    {
                        _ServiceSettings.RemoveAt(i);
                    }
                    return Task.FromResult(0);
                }
            }
            if (update.Type == ServiceSettingUpdateType.Update)
            {
                _ServiceSettings.Add(new DisplayService() { Model = this, Data = update.Data });
            }
            return Task.FromResult(0);
        }

        public Task OnLogoData(LogoData logoData)
        {
            if (DispatchIfRequired(() => OnLogoData(logoData)))
                return Task.FromResult(0);
            TraceReceive("LogoData", logoData?.FileName);
            var service = _ServiceSettings
                .FirstOrDefault(s => s.Data.ServiceId == logoData.ServiceId);
            if (service != null)
            {
                var logo = service.LogoList
                    .FirstOrDefault(s => s.Setting.FileName == logoData.FileName);
                if (logo != null)
                {
                    logo.Data = logoData;
                }
            }
            return Task.FromResult(0);
        }

        public Task OnDrcsData(DrcsImageUpdate update)
        {
            if (DispatchIfRequired(() => OnDrcsData(update)))
                return Task.FromResult(0);
            TraceReceive(
                "DrcsData",
                update == null ? "null" : $"Type={update.Type}, Image={(update.Image != null ? "1" : "0")}, ListCount={update.ImageList?.Count ?? 0}");
            Action<DrcsImage> procItem = image => {
                var item = drcsImageList_.FirstOrDefault(s => s.MD5 == image.MD5);
                if (item == null)
                {
                    if(update.Type == DrcsUpdateType.Update)
                    {
                        drcsImageList_.Add(image);
                    }
                }
                else
                {
                    if(update.Type == DrcsUpdateType.Remove)
                    {
                        drcsImageList_.Remove(item);
                    }
                    else
                    {
                        drcsImageList_[drcsImageList_.IndexOf(item)] = image;
                    }
                }
            };
            if(update.Image != null)
            {
                procItem(update.Image);
            }
            if(update.ImageList != null)
            {
                foreach (var item in update.ImageList)
                {
                    procItem(item);
                }
            }
            return Task.FromResult(0);
        }

        public Task OnAddResult(string requestId)
        {
            // 何もしなくていい
            return Task.FromResult(0);
        }

        public DisplayProfile WrapProfile(ProfileSetting profile)
        {
            return new DisplayProfile(profile, this,
                Enumerable.Range(0, DisplayResource.MAX).Select(
                    s => new DisplayResource() { Model = profile, Phase = s }).ToArray());
        }

        public Task OnProfile(ProfileUpdate data)
        {
            if (DispatchIfRequired(() => OnProfile(data)))
                return Task.FromResult(0);
            TraceReceive(
                "Profile",
                data == null ? "null" : $"Type={data.Type}, Name={data.Profile?.Name ?? data.NewName ?? "(null)"}");
            if(data.Type == UpdateType.Clear)
            {
                ProfileList.Clear();
                return Task.FromResult(0);
            }
            var profile = ProfileList.FirstOrDefault(s => s.Data.Name == data.Profile.Name);
            if (data.Type == UpdateType.Add || data.Type == UpdateType.Update)
            {
                if(profile == null)
                {
                    profile = WrapProfile(data.Profile);
                    ProfileList.Add(profile);

                    if(currentNewProfile != null && data.Profile.Name == currentNewProfile)
                    {
                        // 新しく追加したプロファイル
                        SelectedProfile = profile;
                    }
                    else if(SelectedProfile != null && SelectedProfile.Data.Name == data.Profile.Name)
                    {
                        // 選択中のプロファイルが更新された
                        SelectedProfile = profile;
                    }
                }

                if(data.NewName != null)
                {
                    // リネーム
                    profile.Name = data.NewName;
                }

                currentNewProfile = null;

                profile.SetEncoderOptions(
                    data.Profile.X264Option, data.Profile.X265Option,
                    data.Profile.QSVEncOption, data.Profile.NVEncOption,
                    data.Profile.X262Option);
                profile.EncoderTypeInt = (int)data.Profile.EncoderType;
                profile.ForceSAR = data.Profile.ForceSAR;
                profile.ForceSARWidth = data.Profile.ForceSARWidth;
                profile.ForceSARHeight = data.Profile.ForceSARHeight;
                profile.PreBatchFile = data.Profile.PreBatchFile;
                profile.PreEncodeBatchFile = data.Profile.PreEncodeBatchFile;
                profile.PostBatchFile = data.Profile.PostBatchFile;
                profile.CustomFilter.FilterPath = data.Profile.FilterPath;
                profile.CustomFilter.PostFilterPath = data.Profile.PostFilterPath;
                profile.AutoBuffer = data.Profile.AutoBuffer;
                profile.BitrateA = data.Profile.Bitrate.A;
                profile.BitrateB = data.Profile.Bitrate.B;
                profile.BitrateH264 = data.Profile.Bitrate.H264;
                profile.BitrateCM = data.Profile.BitrateCM;
                profile.TwoPass = data.Profile.TwoPass;
                profile.SplitSub = data.Profile.SplitSub;
                profile.MinOutputDuration = data.Profile.MinOutputDuration;
                profile.OutputMask = profile.OutputOptionList.FirstOrDefault(s => s.Mask == data.Profile.OutputMask);
                profile.CmCutOffsetFrames = data.Profile.CmCutOffsetFrames;
                profile.JLSCommandFile = data.Profile.JLSCommandFile;
                profile.JLSOption = data.Profile.JLSOption;
                profile.EnableJLSOption = data.Profile.EnableJLSOption;
                profile.ChapterExeOptions = data.Profile.ChapterExeOption;
                profile.DisableChapter = data.Profile.DisableChapter;
                profile.OutputChapter = data.Profile.OutputChapter;
                profile.DisableSubs = data.Profile.DisableSubs;
                profile.DisablePgsSub = data.Profile.DisablePgsSub;
                profile.PgsFontFamily = data.Profile.PgsFontFamily;
                profile.EnableWebVTT = data.Profile.EnableWebVTT;
                profile.SubMode = (int)data.Profile.SubMode;
                profile.WhisperModel = (int)data.Profile.WhisperModel;
                profile.WhisperOption = data.Profile.WhisperOption;
                profile.WhisperParallel = data.Profile.WhisperParallel;
                profile.IgnoreNoDrcsMap = data.Profile.IgnoreNoDrcsMap;
                profile.IgnoreVideoDisplayChanges = data.Profile.IgnoreVideoDisplayChanges;
                profile.AudioFormatChangeMode = data.Profile.AudioFormatChangeMode;
                profile.LooseLogoDetection = data.Profile.LooseLogoDetection;
                profile.IgnoreNoLogo = data.Profile.IgnoreNoLogo;
                profile.NoLogoInCM = data.Profile.NoLogoInCM;
                profile.NoDelogo = data.Profile.NoDelogo;
                profile.ParallelLogoAnalysis = data.Profile.ParallelLogoAnalysis;
                profile.EnableNicoJK = data.Profile.EnableNicoJK;
                profile.NicoJKReferenceMode = data.Profile.NicoJKReferenceMode;
                profile.IgnoreNicoJKError = data.Profile.IgnoreNicoJKError;
                profile.NicoJKLog = data.Profile.NicoJKLog;
                profile.NicoJKFormat720S = data.Profile.NicoJKFormats[0];
                profile.NicoJKFormat720T = data.Profile.NicoJKFormats[1];
                profile.NicoJKFormat1080S = data.Profile.NicoJKFormats[2];
                profile.NicoJKFormat1080T = data.Profile.NicoJKFormats[3];
                profile.MoveInputFile = !data.Profile.DisableMoveInputFile;
                profile.MoveEDCBFiles = profile.MoveInputFile ? data.Profile.MoveEDCBFiles : false;
                profile.NoRemoveTmp = data.Profile.NoRemoveTmp;
                profile.EnableAnalysisReuse = data.Profile.EnableAnalysisReuse;
                profile.DisableLogFile = data.Profile.DisableLogFile;
                profile.EnableCMLogFile = data.Profile.EnableCMLogFile;
                profile.SaveProfileText = data.Profile.SaveProfileText;
                profile.EnableMaxFadeLength = data.Profile.EnableMaxFadeLength;
                profile.MaxFadeLength = data.Profile.MaxFadeLength;
                profile.SystemAviSynthPlugin = data.Profile.SystemAviSynthPlugin;
                profile.Mpeg2DecoderInt = (int)data.Profile.Mpeg2Decoder;
                profile.H264DecoderInt = (int)data.Profile.H264Deocder;
                profile.OutputFormatInt = (int)data.Profile.OutputFormat;
                profile.UseMKVWhenSubExists = data.Profile.UseMKVWhenSubExists;
                profile.TsreplaceRemoveTypeD = data.Profile.TsreplaceRemoveTypeD;
                profile.AddTsreplaceStartupPreroll = data.Profile.AddTsreplaceStartupPreroll;
                profile.Data.TsreplaceMuxTsTempFile = data.Profile.TsreplaceMuxTsTempFile;
                profile.EnableGunreFolder = data.Profile.EnableGunreFolder;
                profile.EnableRename = data.Profile.EnableRename;
                profile.RenameFormat = data.Profile.RenameFormat;
                profile.EnablePmtCut = data.Profile.EnablePmtCut;
                profile.PmtCutHeadRate = data.Profile.PmtCutHeadRate;
                profile.PmtCutTailRate = data.Profile.PmtCutTailRate;
                profile.EncoderParallel = data.Profile.EncoderParallel;
                profile.MuxerAddEncoderCmd = data.Profile.MuxerAddEncoderCmd;
                profile.SARInContainerOnly = data.Profile.SARInContainerOnly;
                for (int i = 0; i < DisplayResource.MAX; i++)
                {
                    profile.Resources[i].Resource = data.Profile.ReqResources[i];
                }

                // filter
                profile.FilterOption = (int)data.Profile.FilterOption;
                profile.Filter.EnableCUDA = data.Profile.FilterSetting.EnableCUDA;
                profile.Filter.EnableDeblock = data.Profile.FilterSetting.EnableDeblock;
                profile.Filter.DeblockQuality = Array.IndexOf(DisplayFilterSetting.DeblockQualityListData, data.Profile.FilterSetting.DeblockQuality);
                profile.Filter.DeblockStrength = (int)data.Profile.FilterSetting.DeblockStrength;
                profile.Filter.DeinterlaceAlgorithm = (int)data.Profile.FilterSetting.DeinterlaceAlgorithm;
                profile.Filter.D3DVP.GPU = (int)data.Profile.FilterSetting.D3dvpGpu;
                profile.Filter.QTGMC.Preset = (int)data.Profile.FilterSetting.QtgmcPreset;
                profile.Filter.KFM.EnableNR = data.Profile.FilterSetting.KfmEnableNr;
                profile.Filter.KFM.EnableUCF = data.Profile.FilterSetting.KfmEnableUcf;
                profile.Filter.KFM.SelectedFPS = Array.IndexOf(FilterKFMViewModel.FPSListData, data.Profile.FilterSetting.KfmFps);
                profile.Filter.KFM.VFR120Fps = data.Profile.FilterSetting.KfmVfr120fps;
                profile.Filter.Yadif.SelectedFPS = Array.IndexOf(FilterYadifViewModel.FPSListData, data.Profile.FilterSetting.YadifFps);
                profile.Filter.ResizeWidth = data.Profile.FilterSetting.ResizeWidth;
                profile.Filter.ResizeHeight = data.Profile.FilterSetting.ResizeHeight;
                profile.Filter.EnableTemporalNR = data.Profile.FilterSetting.EnableTemporalNR;
                profile.Filter.EnableDeband = data.Profile.FilterSetting.EnableDeband;
                profile.Filter.EnableEdgeLevel = data.Profile.FilterSetting.EnableEdgeLevel;

                profile.IsModified = false;

                if(SelectedProfile == null)
                {
                    if(profile.Data.Name == "デフォルト")
                    {
                        // 選択中のプロファイルがなかったらデフォルトを選択
                        SelectedProfile = profile;
                    }
                }
                profile.AdditionalEraseLogo = data.Profile.AdditionalEraseLogo;
                profile.EnableAudioEncode = data.Profile.EnableAudioEncode;
                profile.AudioEncoderTypeInt = (int)data.Profile.AudioEncoderType;
                profile.AudioBitrateInKbps = data.Profile.AudioBitrateInKbps;
                profile.Mpeg2Partial = data.Profile.Mpeg2Partial;

                profile.PreEncodeBatchFile = data.Profile.PreEncodeBatchFile;
                profile.IsModified = false;
                profile.RememberAppliedProfile();
            }
            else
            {
                if(profile != null)
                {
                    if (SelectedProfile == profile && ProfileList.Count >= 2)
                    {
                        // 選択中だった場合は別のを選択させる
                        if (ProfileList.Last() == profile)
                        {
                            SelectedProfile = ProfileList[ProfileList.Count - 2];
                        }
                        else
                        {
                            SelectedProfile = ProfileList[ProfileList.IndexOf(profile) + 1];
                        }
                    }
                    ProfileList.Remove(profile);
                }
            }
            return Task.FromResult(0);
        }

        public Task OnAutoSelect(AutoSelectUpdate data)
        {
            if (DispatchIfRequired(() => OnAutoSelect(data)))
                return Task.FromResult(0);
            TraceReceive(
                "AutoSelect",
                data == null ? "null" : $"Type={data.Type}, Name={data.Profile?.Name ?? data.NewName ?? "(null)"}");
            if (data.Type == UpdateType.Clear)
            {
                AutoSelectList.Clear();
                return Task.FromResult(0);
            }
            var profile = AutoSelectList.FirstOrDefault(s => s.Model.Name == data.Profile.Name);
            if (data.Type == UpdateType.Add || data.Type == UpdateType.Update)
            {
                if (profile == null)
                {
                    profile = new DisplayAutoSelect() {
                        Model = data.Profile
                    };
                    AutoSelectList.Add(profile);

                    if(currentNewAutoSelect != null && data.Profile.Name == currentNewAutoSelect)
                    {
                        // 新しく追加した自動選択
                        SelectedAutoSelect = profile;
                    }
                    else if (SelectedAutoSelect != null && SelectedAutoSelect.Model.Name == data.Profile.Name)
                    {
                        // 選択中の自動選択プロファイルが更新された
                        SelectedAutoSelect = profile;
                    }
                }

                if (data.NewName != null)
                {
                    // リネーム
                    profile.Name = data.NewName;
                }

                currentNewAutoSelect = null;

                var conds = new ObservableCollection<DisplayCondition>();
                foreach (var cond in data.Profile.Conditions.Select(s =>
                {
                    var cond = new DisplayCondition()
                    {
                        Model = this,
                        Item = s,
                        SelectedProfile = ProfileList.FirstOrDefault(p => p.Data.Name == s.Profile)
                    };
                    cond.Initialize();
                    return cond;
                }))
                {
                    conds.Add(cond);
                }
                int selectedIndex = profile.SelectedIndex;
                profile.Conditions = conds;
                profile.SelectedIndex = selectedIndex;

                if (SelectedAutoSelect == null && UIState.Model != null)
                {
                    if (profile.Model.Name == "デフォルト")
                    {
                        // 選択中のプロファイルがなかったらデフォルトを選択
                        SelectedAutoSelect = profile;
                    }
                }
            }
            else
            {
                if (profile != null)
                {
                    if(SelectedAutoSelect == profile && AutoSelectList.Count >= 2)
                    {
                        // 選択中だった場合は別のを選択させる
                        if(AutoSelectList.Last() == profile)
                        {
                            SelectedAutoSelect = AutoSelectList[AutoSelectList.Count - 2];
                        }
                        else
                        {
                            SelectedAutoSelect = AutoSelectList[AutoSelectList.IndexOf(profile) + 1];
                        }
                    }
                    AutoSelectList.Remove(profile);
                }
            }
            return Task.FromResult(0);
        }

        public Task CancelSleep()
        {
            return Server.CancelSleep();
        }
    }
}
