#define PROFILE
using Amatsukaze.Lib;
using Amatsukaze.Server.Rest;
using Amatsukaze.Server.Update;
using Amatsukaze.Shared;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Globalization;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Dataflow;

namespace Amatsukaze.Server
{
    public class EncodeServer : NotificationBase, IEncodeServer, ISleepCancel, IDisposable
    {
        [DataContract]
        public class AppData : IExtensibleDataObject
        {
            [DataMember]
            public Setting setting;
            [DataMember, Obsolete("EncodeServer.UIState_を使ってください", false)]
            public UIState uiState;
            [DataMember]
            public MakeScriptData scriptData;
            [DataMember]
            public ServiceSetting services;
            [DataMember]
            public FinishSetting finishSetting;

            // 0: ～4.0.3
            // 1: 4.1.0～ DRCS文字のハッシュ並びを修正
            // 2: 8.6.0～ uiState(History)を別ファイル化
            [DataMember]
            public int Version;

            public ExtensionDataObject ExtensionData { get; set; }
        }

        private class EncodeException : Exception
        {
            public EncodeException(string message)
                : base(message)
            {
            }
        }

        internal IUserClient Client { get; private set; }
        public Task ServerTask { get; private set; }
        // スタンドアロン版でAddTaskから投入を受け付けるためのloopback待ち受け。サーバー版ではnull。
        private ClientManager standaloneClientManager;
        internal AppData AppData_ { get; private set; }

        private readonly int serverPort;
        // スタンドアロンで前回使えたRESTポート。Initより前に設定する。0は未保存。
        public int PreferredRestPort { get; set; }
        public int ActualRestApiPort => restApiHost?.Port ?? 0;
        private MultiUserClient multiClient;
        private RestStateStore restState;
        private RestApiHost restApiHost;
        internal UpdateManager UpdateManager { get; private set; }

        private Action finishRequested;

        private QueueManager queueManager;
        private AutoLogoPendingResolver autoLogoPendingResolver;
        private ScheduledQueue scheduledQueue;
        private WorkerPool workerPool;

        private FinishActionRunner finishActionRunner;
        private BatchFileRunner batchFileRunner;
        private readonly SemaphoreSlim addScriptSemaphore = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim encodeScriptSemaphore = new SemaphoreSlim(1, 1);

        private LogData logData = new LogData() { Items = new List<LogItem>() };
        private CheckLogData checkLogData = new CheckLogData() { Items = new List<CheckLogItem>() };
        private SortedDictionary<string, DiskItem> diskMap = new SortedDictionary<string, DiskItem>();

        internal readonly AffinityCreator affinityCreator = new AffinityCreator();

        private Dictionary<string, ProfileSetting> profiles = new Dictionary<string, ProfileSetting>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, AutoSelectProfile> autoSelects = new Dictionary<string, AutoSelectProfile>(StringComparer.OrdinalIgnoreCase);
        private List<string> JlsCommandFiles = new List<string>();
        private List<string> MainScriptFiles = new List<string>();
        private List<string> PostScriptFiles = new List<string>();
        private List<string> AddQueueBatFiles = new List<string>();
        private List<string> PreBatFiles = new List<string>();
        private List<string> PostBatFiles = new List<string>();
        private List<string> PreEncodeBatFiles = new List<string>();
        private List<string> QueueFinishBatFiles = new List<string>();
        private DRCSManager drcsManager;

        private UIState UIState_ = new UIState() { OutputPathHistory = new List<string>() };
        private OrderedSet<string> OutPathHistory = new OrderedSet<string>();

        internal SemaphoreSlim GetScriptSemaphore(ScriptPhase phase)
        {
            if (!(AppData_?.setting?.ExclusiveBatExec ?? false))
            {
                return null;
            }

            return phase == ScriptPhase.OnAdd ? addScriptSemaphore : encodeScriptSemaphore;
        }

        // キューに追加されるTSを解析するスレッド
        private Task queueThread;
        private BufferBlock<object> queueQ = new BufferBlock<object>();

        // ロゴファイルやJLSコマンドファイルを監視するスレッド
        private Task watchFileThread;
        private BufferBlock<int> watchFileQ = new BufferBlock<int>();
        // 起動直後の投入でプロファイルが未選択にならないよう、初回のファイル走査を待つ。
        private readonly TaskCompletionSource<bool> firstFileScan = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private bool serviceListUpdated;

        // 設定を保存するスレッド
        private Task saveSettingThread;
        private BufferBlock<int> saveSettingQ = new BufferBlock<int>();
        private bool settingUpdated;
        private bool uiStateUpdated;
        private bool autoSelectUpdated;

        // DRCS処理用スレッド
        private Task drcsThread;
        private BufferBlock<int> drcsQ = new BufferBlock<int>();

        private IDisposable preventSuspend;

        // プロファイル未選択状態のダミープロファイル
        public ProfileSetting PendingProfile { get; private set; }

        internal ResourceManager ResourceManager { get; private set; } = new ResourceManager();

        private PauseScheduler pauseScheduler;

        // データファイル
        private DataFile<LogItem> logFile;
        private DataFile<CheckLogItem> checkLogFile;

        #region QueuePaused変更通知プロパティ
        private bool _QueuePaused = false;

        public bool QueuePaused {
            get { return _QueuePaused; }
            set { 
                if (_QueuePaused == value)
                    return;
                _QueuePaused = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region EncodePaused変更通知プロパティ
        private bool encodePaused = false;

        public bool EncodePaused {
            get { return encodePaused; }
            set {
                if (encodePaused == value)
                    return;
                encodePaused = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region NowEncoding変更通知プロパティ
        private bool nowEncoding = false;

        public bool NowEncoding {
            get { return nowEncoding; }
            set {
                if (nowEncoding == value)
                    return;
                nowEncoding = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region Progress変更通知プロパティ
        private double _Progress;

        public double Progress {
            get { return _Progress; }
            set { 
                if (_Progress == value)
                    return;
                _Progress = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        #region SleepCancelData変更通知プロパティ
        private FinishSetting _SleepCancelData;

        public FinishSetting SleepCancel {
            get { return _SleepCancelData; }
            set { 
                if (_SleepCancelData == value)
                    return;
                _SleepCancelData = value;
                RaisePropertyChanged();
            }
        }
        #endregion

        private static async Task ListenStandalone(ClientManager manager, int port)
        {
            try
            {
                await manager.Listen(port, IPAddress.Loopback);
            }
            catch (Exception e)
            {
                // 待ち受けに失敗してもスタンドアロン版の操作は続ける。この場合AddTaskからは投入できない。
                Util.AddLog($"スタンドアロン版でAddTaskの受付を開始できませんでした。ポート: {port}", e);
            }
        }

        public ClientManager ClientManager {
            get {
                // スタンドアロン版のloopback待ち受けはAddTask用なので、サーバー版のクライアント管理としては扱わない。
                if (standaloneClientManager != null)
                {
                    return null;
                }
                if (Client is ClientManager manager)
                {
                    return manager;
                }
                if (Client is MultiUserClient multi && multi.TryGet(out ClientManager cm))
                {
                    return cm;
                }
                return null;
            }
        }

        internal int ServerPortForRest {
            get { return serverPort; }
        }

        public Dictionary<int, ServiceSettingElement> ServiceMap { get { return AppData_.services.ServiceMap; } }

        private static readonly string version;

        static EncodeServer()
        {
            try
            {
                var exePath = Process.GetCurrentProcess().MainModule.FileName;
                if (!string.IsNullOrEmpty(exePath))
                {
                    var info = FileVersionInfo.GetVersionInfo(exePath);
                    var detected = info.FileVersion;
                    if (string.IsNullOrWhiteSpace(detected))
                    {
                        detected = info.ProductVersion;
                    }
                    if (string.IsNullOrWhiteSpace(detected))
                    {
                        detected = Assembly.GetExecutingAssembly()
                            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                    }
                    if (string.IsNullOrWhiteSpace(detected))
                    {
                        detected = Assembly.GetExecutingAssembly().GetName().Version?.ToString();
                    }
                    version = string.IsNullOrWhiteSpace(detected) ? "0.0.0.0" : detected;
                }
                else
                {
                    version = Assembly.GetExecutingAssembly().GetName().Version.ToString();
                }
            }
            catch
            {
                version = "0.0.0.0";
            }
        }

        public string Version {
            get {
                return version;
            }
        }

        public string LastUsedProfile {
            get { return UIState_.LastUsedProfile; }
            set {
                if (UIState_.LastUsedProfile != value)
                {
                    UIState_.LastUsedProfile = value;
                    uiStateUpdated = true;
                }
            }
        }

        public string LastAddQueueBat {
            get { return UIState_.LastAddQueueBat; }
            set {
                if (UIState_.LastAddQueueBat != value)
                {
                    UIState_.LastAddQueueBat = value;
                    uiStateUpdated = true;
                }
            }
        }

        internal DateTime? LastUpdateCheckedAt {
            get { return UIState_.LastUpdateCheckedAt; }
        }

        internal void SetLastUpdateCheckedAt(DateTime value)
        {
            if (UIState_.LastUpdateCheckedAt != value)
            {
                UIState_.LastUpdateCheckedAt = value;
                uiStateUpdated = true;
            }
        }

        public EncodeServer(int port, IUserClient client, Action finishRequested)
        {
#if PROFILE
            var prof = new Profile();
#endif
            this.finishRequested = finishRequested;
            serverPort = port;

            // 起動時の実行コンテキストをログに残す（EDCB連携等の環境切り分け用）
            Util.AddLog("[起動診断] " + ServerSupport.GetExecutionContextSummary(), null);
            if (ServerSupport.IsNonInteractiveServiceContext(out var contextReason))
            {
                Util.AddLog($"[起動診断] 警告: {contextReason}。" +
                    "ネットワークドライブが見えない・AviSynthプラグインがエラーになる等の問題が起きる場合は、" +
                    "サーバーをユーザーセッションで事前に起動してください。", null);
            }

            queueManager = new QueueManager(this);
            autoLogoPendingResolver = new AutoLogoPendingResolver(this);
            drcsManager = new DRCSManager(this);

            LoadAppData();
            LoadUIState();
            LoadAutoSelectData();
            if (client != null)
            {
                // スタンドアロン
                this.Client = client;

                // AddTaskから投入できるよう、このPC内(127.0.0.1)だけで旧プロトコルを待ち受ける。
                standaloneClientManager = new ClientManager(this);
                _ = ListenStandalone(standaloneClientManager, port);
            }
            else
            {
                var clientManager = new ClientManager(this);
                ServerTask = clientManager.Listen(port);
                this.Client = clientManager;
                RaisePropertyChanged("ClientManager");
            }

            multiClient = new MultiUserClient(this.Client);
            // スタンドアロン版でも受理通知などをAddTaskの接続へ配る。
            multiClient.Add(standaloneClientManager);
            this.Client = multiClient;

            var restPort = RestApiHost.GetEnabledPort(port);
            if (restPort > 0)
            {
                restState = new RestStateStore(this);
                multiClient.Add(restState);
                restApiHost = new RestApiHost(this, restState, restPort)
                {
                    // プロセス内クライアントがいるときがスタンドアロン。ポートは自動で空きを選ぶ。
                    AutoSelectPort = client != null
                };
            }
#if PROFILE
            prof.PrintTime("EncodeServer 1");
#endif
            PendingProfile = new ProfileSetting()
            {
                Name = "プロファイル未選択",
                LastUpdate = DateTime.MinValue,
            };

            scheduledQueue = new ScheduledQueue();
            workerPool = new WorkerPool()
            {
                Queue = scheduledQueue,
                NewWorker = id => new TranscodeWorker(id, this),
                OnStart = async () => {
                    if(!Directory.Exists(GetDRCSDirectoryPath()))
                    {
                        Directory.CreateDirectory(GetDRCSDirectoryPath());
                    }
                    if(!File.Exists(GetDRCSMapPath()))
                    {
                        using (File.Create(GetDRCSMapPath())) { }
                    }
                    if (AppData_.setting.ClearWorkDirOnStart)
                    {
                        CleanTmpDir();
                    }
                    await CancelSleep(); // 大丈夫だと思うけどきれいにしておく
                    NowEncoding = true;
                    Progress = 0;
                    await RequestState(StateChangeEvent.WorkersStarted);
                },
                OnFinish = async ()=> {
                    Debug.Print($"[QueueFinish] キュー終了処理開始");
                    NowEncoding = false;
                    Progress = 1;
                    if(disposedValue)
                    {
                        Debug.Print($"[QueueFinish] アプリケーション終了中、処理をスキップ");
                        return;
                    }
                    await RequestState(StateChangeEvent.WorkersFinished);
                    if (preventSuspend != null)
                    {
                        preventSuspend.Dispose();
                        preventSuspend = null;
                    }

                    // バッチファイル実行（設定されている場合）
                    Debug.Print($"[QueueFinish] ExecuteBatchAfterQueue: {AppData_.setting.ExecuteBatchAfterQueue}");
                    Debug.Print($"[QueueFinish] BatchFileAfterQueuePath: '{AppData_.setting.BatchFileAfterQueuePath}'");
                    
                    if (AppData_.setting.ExecuteBatchAfterQueue && !string.IsNullOrEmpty(AppData_.setting.BatchFileAfterQueuePath))
                    {
                        try
                        {
                            // 相対名（bat一覧からの選択）の場合はbatディレクトリ配下に解決
                            string path = AppData_.setting.BatchFileAfterQueuePath;
                            string resolved = path;
                            try
                            {
                                if (!Path.IsPathRooted(path))
                                {
                                    resolved = Path.Combine(GetBatDirectoryPath(), path);
                                    Debug.Print($"[QueueFinish] 相対パスを解決: '{path}' -> '{resolved}'");
                                }
                                else
                                {
                                    Debug.Print($"[QueueFinish] 絶対パスを使用: '{resolved}'");
                                }
                            }
                            catch(Exception ex) 
                            { 
                                Debug.Print($"[QueueFinish] パス解決エラー: {ex.Message}");
                            }

                            Debug.Print($"[QueueFinish] バッチファイル実行開始: '{resolved}'");
                            batchFileRunner = new BatchFileRunner(resolved);
                            await batchFileRunner.WaitForCompletion();
                            Debug.Print($"[QueueFinish] バッチファイル実行完了");
                        }
                        catch (Exception ex)
                        {
                            // バッチファイル実行エラーをログに記録
                            Debug.Print($"[QueueFinish] バッチファイル実行に失敗しました: {ex.Message}");
                            Debug.Print($"[QueueFinish] スタックトレース: {ex.StackTrace}");
                        }
                    }
                    else
                    {
                        Debug.Print($"[QueueFinish] バッチファイル実行をスキップ (設定無効またはパス未指定)");
                    }

                    // sleep/シャットダウン処理（設定されている場合）
                    Debug.Print($"[QueueFinish] FinishAction: {AppData_.finishSetting.Action}");
                    Debug.Print($"[QueueFinish] NoActionExe: {AppData_.setting.NoActionExe}");
                    
                    if (AppData_.finishSetting.Action != FinishAction.None
                        && (!AppData_.setting.NoActionExe || !FinishActionRunner.CheckNoActionExeExists(AppData_.setting.NoActionExeList)))
                    {
                        Debug.Print($"[QueueFinish] sleep/シャットダウン処理開始");
                        // 2重に走るのは回避する
                        await CancelSleep();
                        finishActionRunner = new FinishActionRunner(
                            AppData_.finishSetting.Action, AppData_.finishSetting.Seconds, AppData_.setting.NoActionExe, AppData_.setting.NoActionExeList,
                            () =>
                            {
                                if (disposedValue || NowEncoding || !Util.IsServerWindows()) return;
                                Util.AddLog("エンコード後の設定に従ってAmatsukazeを終了します。", null);
                                // 単体起動時は内蔵GUIだけに通知し、外部クライアントは終了させない。
                                if (client != null) client.Finish();
                                else finishRequested?.Invoke();
                            });
                        SleepCancel = new FinishSetting()
                        {
                            Action = AppData_.finishSetting.Action,
                            Seconds = AppData_.finishSetting.Seconds - 2
                        };
                        await Client?.OnUIData(new UIData()
                        {
                            SleepCancel = SleepCancel
                        });
                        Debug.Print($"[QueueFinish] sleep/シャットダウン処理設定完了");
                    }
                    else
                    {
                        Debug.Print($"[QueueFinish] sleep/シャットダウン処理をスキップ");
                    }
                    
                    Debug.Print($"[QueueFinish] キュー終了処理完了");
                },
                OnError = (id, mes, e) =>
                {
                    if(e != null)
                    {
                        return FatalError(id, mes, e);
                    }
                    else
                    {
                        return NotifyMessage(id, mes, true);
                    }
                }
            };
            workerPool.SetNumParallel(AppData_.setting.NumParallel);
            scheduledQueue.WorkerPool = workerPool;
            
            SetScheduleParam(AppData_.setting.SchedulingEnabled, 
                AppData_.setting.NumGPU, AppData_.setting.MaxGPUResources);

            pauseScheduler = new PauseScheduler(this, workerPool);
            UpdateManager = new UpdateManager(this);

#if PROFILE
            prof.PrintTime("EncodeServer 2");
#endif
        }

        // コンストラクタはasyncにできないのでasyncする処理は分離
        public async Task Init()
        {
            Debug.Print("[Init] 初期化処理を開始します");
            
#if PROFILE
            var prof = new Profile();
#endif
            // 古いバージョンからの更新処理
            Debug.Print("[Init] 古いバージョンからの更新処理を開始します");
            try
            {
                UpdateFromOldVersion();
                Debug.Print("[Init] 古いバージョンからの更新処理が完了しました");
            }
            catch (Exception ex)
            {
                Debug.Print($"[Init] 古いバージョンからの更新処理でエラーが発生しました: {ex.Message}");
                throw;
            }
            
#if PROFILE
            prof.PrintTime("EncodeServer A");
#endif
            // エンコードを開始する前にログは読み込んでおく
            Debug.Print("[Init] ログファイルの初期化を開始します");
            try
            {
                logFile = new DataFile<LogItem>(GetHistoryFilePathV2());
                checkLogFile = new DataFile<CheckLogItem>(GetCheckHistoryFilePath());
                Debug.Print("[Init] ログファイルオブジェクトの作成が完了しました");

                logData.Items = await logFile.Read();
                checkLogData.Items = await checkLogFile.Read();
                Debug.Print($"[Init] ログデータの読み込みが完了しました (logData: {logData.Items.Count}件, checkLogData: {checkLogData.Items.Count}件)");
            }
            catch (Exception ex)
            {
                Debug.Print($"[Init] ログファイルの初期化でエラーが発生しました: {ex.Message}");
                throw;
            }
            
#if PROFILE
            prof.PrintTime("EncodeServer B");
#endif
            // キュー状態を戻す
            Debug.Print("[Init] キュー状態の復元を開始します");
            try
            {
                queueManager.LoadAppData();
                Debug.Print("[Init] キュー状態の復元が完了しました");
                autoLogoPendingResolver?.ScheduleEligiblePendingItems();
                
                if (AppData_.setting.PauseOnStarted && queueManager.GetQueueSnapshot().Any(s => s.IsActive))
                {
                    // アクティブなアイテムがある状態から開始する場合はキューを凍結する
                    Debug.Print("[Init] アクティブなアイテムがあるためキューを凍結します");
                    QueuePaused = true;
                    workerPool.SetPause(true, false);
                    queueManager.UpdateQueueItems(null);
                    Debug.Print("[Init] キューの凍結が完了しました");
                }
            }
            catch (Exception ex)
            {
                Debug.Print($"[Init] キュー状態の復元でエラーが発生しました: {ex.Message}");
                throw;
            }

            // DRCS文字情報解析に回す
            Debug.Print("[Init] DRCS文字情報解析の準備を開始します");
            try
            {
                foreach (var item in logData.Items)
                {
                    drcsManager.AddLogFile(GetLogFileBase(item.EncodeStartDate) + ".txt",
                        item.SrcPath, item.EncodeFinishDate);
                }
                foreach (var item in checkLogData.Items)
                {
                    drcsManager.AddLogFile(GetCheckLogFileBase(item.CheckStartDate) + ".txt",
                        item.SrcPath, item.CheckStartDate);
                }
                Debug.Print($"[Init] DRCS文字情報解析の準備が完了しました (logData: {logData.Items.Count}件, checkLogData: {checkLogData.Items.Count}件)");
            }
            catch (Exception ex)
            {
                Debug.Print($"[Init] DRCS文字情報解析の準備でエラーが発生しました: {ex.Message}");
                throw;
            }
            
#if PROFILE
            prof.PrintTime("EncodeServer C");
#endif
            Debug.Print("[Init] バックグラウンドスレッドの開始を開始します");
            try
            {
                // asyncメソッドは最初のawaitまで呼び出し元スレッドで同期実行されるため、
                // 起動時に重い処理/例外経路へ入ると初期化がブロックされることがある。
                // 初期化シーケンスを確実に進めるため、明示的にThreadPool上で起動する。
                watchFileThread = Task.Run(WatchFileThread);
                saveSettingThread = Task.Run(SaveSettingThread);
                queueThread = Task.Run(QueueThread);
                drcsThread = Task.Run(DrcsThread);
                Debug.Print("[Init] バックグラウンドスレッドの開始が完了しました");
            }
            catch (Exception ex)
            {
                Debug.Print($"[Init] バックグラウンドスレッドの開始でエラーが発生しました: {ex.Message}");
                throw;
            }
            
#if PROFILE
            prof.PrintTime("EncodeServer D");
#endif
            Debug.Print("[Init] 初期化処理が正常に完了しました");

            if (restApiHost != null)
            {
                try
                {
                    restApiHost.PreferredPort = PreferredRestPort;
                    await restApiHost.StartAsync();
                    Util.AddLog($"[REST] APIサーバを起動しました。port={restApiHost.Port}", null);
                }
                catch (Exception ex)
                {
                    // サーバー/CLIは指定ポートで失敗したら起動自体を止める。
                    // スタンドアロンも空きが一つも無いときは同様に止める。
                    Util.AddLog($"[REST] APIサーバ起動失敗: {ex.Message}", ex);
                    throw;
                }
            }
            // 更新チェックはサーバー初期化の完了後にバックグラウンドで開始する
            UpdateManager.Start();
        }

        #region IDisposable Support
        private bool disposedValue = false; // 重複する呼び出しを検出するには

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                disposedValue = true;

                if (disposing)
                {
                    // TODO: マネージ状態を破棄します (マネージ オブジェクト)。

                    UpdateManager?.Dispose();

                    // スタンドアロン版の待ち受けを止め、接続中のAddTaskを切断する。
                    standaloneClientManager?.Finish();

                    // キュー状態を保存する
                    try
                    {
                        queueManager.SaveQueueData(false);
                    }
                    catch(Exception)
                    {
                        // Dispose中の例外は仕方ないので無視する
                    }

                    // 終了時にプロセスが残らないようにする
                    if (workerPool != null)
                    {
                        workerPool.SetNumParallel(0);
                        foreach (var worker in workerPool.Workers.Cast<TranscodeWorker>())
                        {
                            if (worker != null)
                            {
                                worker.CancelCurrentItem();
                            }
                        }
                    }

                    // バッチファイルランナーとFinishActionRunnerをキャンセル
                    if (batchFileRunner != null)
                    {
                        batchFileRunner.Cancel();
                        batchFileRunner = null;
                    }
                    if (finishActionRunner != null)
                    {
                        finishActionRunner.Canceled = true;
                        finishActionRunner = null;
                    }

                    addScriptSemaphore.Dispose();
                    encodeScriptSemaphore.Dispose();

                    queueQ.Complete();
                    watchFileQ.Complete();
                    saveSettingQ.Complete();
                    drcsQ.Complete();
                    pauseScheduler.Complete();

                    if (settingUpdated)
                    {
                        settingUpdated = false;
                        try
                        {
                            SaveAppData();
                        }
                        catch (Exception)
                        {
                            // Dispose中の例外は仕方ないので無視する
                        }
                    }

                    if (uiStateUpdated)
                    {
                        uiStateUpdated = false;
                        try
                        {
                            SaveUIState();
                        }
                        catch (Exception)
                        {
                            // Dispose中の例外は仕方ないので無視する
                        }
                    }

                    if (autoSelectUpdated)
                    {
                        autoSelectUpdated = false;
                        try
                        {
                            SaveAutoSelectData();
                        }
                        catch (Exception)
                        {
                            // Dispose中の例外は仕方ないので無視する
                        }
                    }

                    if (preventSuspend != null)
                    {
                        preventSuspend.Dispose();
                        preventSuspend = null;
                    }

                    if (restApiHost != null)
                    {
                        try
                        {
                            Util.AddLog("[Server] REST APIサーバーを停止しています...", null);
                            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                            {
                                // StopAsync内部がSynchronizationContextに捕捉されると停止が完了しないため、
                                // ThreadPool上で実行して継続を確実に進める
                                Task.Run(() => restApiHost.StopAsync(cts.Token)).GetAwaiter().GetResult();
                            }
                            Util.AddLog("[Server] REST APIサーバーを停止しました。", null);
                        }
                        catch (OperationCanceledException)
                        {
                            Util.AddLog("[Server] REST APIサーバーの停止がタイムアウトしました。強制終了します。", null);
                        }
                        catch (Exception ex)
                        {
                            Util.AddLog($"[Server] REST APIサーバーの停止中にエラーが発生しました: {ex.Message}", ex);
                        }
                    }

                    DeleteOldLogFile();
                }

                // TODO: アンマネージ リソース (アンマネージ オブジェクト) を解放し、下のファイナライザーをオーバーライドします。
                // TODO: 大きなフィールドを null に設定します。

            }
        }

        // TODO: 上の Dispose(bool disposing) にアンマネージ リソースを解放するコードが含まれる場合にのみ、ファイナライザーをオーバーライドします。
        // ~EncodeServer() {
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

        #region Path
        private string GetSettingFilePath()
        {
            return Path.Combine("config", "AmatsukazeServer.xml");
        }

        private string GetUIStateFilePath()
        {
            return Path.Combine("config", "UIState.xml");
        }

        private string GetAutoSelectFilePath()
        {
            return Path.Combine("config", "AutoSelectProfile.xml");
        }

        internal string GetQueueFilePath()
        {
            return Path.Combine("data", "Queue.xml");
        }

        private string GetHistoryFilePathV1()
        {
            return Path.Combine("data", "EncodeHistory.xml");
        }

        private string GetHistoryFilePathV2()
        {
            return Path.Combine("data", "EncodeHistoryV2.xml");
        }

        internal string GetLogFileBase(DateTime start)
        {
            return Path.Combine("data", "logs", start.ToString("yyyy-MM-dd_HHmmss.fff", CultureInfo.InvariantCulture));
        }

        private string ReadLogFIle(DateTime start)
        {
            var logpath = GetLogFileBase(start) + ".txt";
            if (File.Exists(logpath) == false)
            {
                return "ログファイルが見つかりません。パス: " + logpath;
            }
            return File.ReadAllText(logpath, Util.AmatsukazeDefaultEncoding);
        }

        private string GetCheckHistoryFilePath()
        {
            return Path.Combine("data", "CheckHistory.xml");
        }

        internal string GetCheckLogFileBase(DateTime start)
        {
            return Path.Combine("data", "checklogs", start.ToString("yyyy-MM-dd_HHmmss.fff", CultureInfo.InvariantCulture));
        }

        private string ReadCheckLogFIle(DateTime start)
        {
            var logpath = GetCheckLogFileBase(start) + ".txt";
            if (File.Exists(logpath) == false)
            {
                return "ログファイルが見つかりません。パス: " + logpath;
            }
            return File.ReadAllText(logpath, Util.AmatsukazeDefaultEncoding);
        }

        internal string ResolveTaskLogPath(QueueItem item)
        {
            if (item == null || item.EncodeStart == DateTime.MinValue)
            {
                return null;
            }
            var path = item.IsCheck
                ? GetCheckLogFileBase(item.EncodeStart) + ".txt"
                : GetLogFileBase(item.EncodeStart) + ".txt";
            return File.Exists(path) ? path : null;
        }

        private string GetLogoDirectoryPath()
        {
            return Path.GetFullPath("logo");
        }

        private string GetLogoFilePath(string fileName)
        {
            return Path.Combine(GetLogoDirectoryPath(), fileName);
        }

        internal string GetLogoFilePathForRest(string fileName)
        {
            return GetLogoFilePath(fileName);
        }

        internal void DeleteLogoFileForRest(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || fileName == LogoSetting.NO_LOGO ||
                Path.GetFileName(fileName) != fileName)
            {
                throw new IOException("不正なロゴファイル名です: " + fileName);
            }

            var filePath = GetLogoFilePath(fileName);
            File.Delete(filePath);
        }

        private string GetJLDirectoryPath()
        {
            return Path.GetFullPath("JL");
        }

        internal string GetAvsDirectoryPath()
        {
            return Path.GetFullPath("avs");
        }

        internal string GetAvsCacheDirectoryPath()
        {
            return Path.GetFullPath("avscache");
        }

        internal string GetBatDirectoryPath()
        {
            return Path.GetFullPath("bat");
        }

        internal string GetDRCSDirectoryPath()
        {
            return Path.GetFullPath("drcs");
        }

        internal string GetSoundDirectoryPath()
        {
            return Path.GetFullPath("sound");
        }

        internal string GetDRCSImagePath(string md5)
        {
            return GetDRCSImagePath(GetDRCSDirectoryPath(), md5);
        }

        private string GetDRCSImagePath(string dirPath, string md5)
        {
            return Path.Combine(dirPath, md5 + ".bmp");
        }

        internal string GetDRCSMapPath()
        {
            return GetDRCSMapPath(GetDRCSDirectoryPath());
        }

        internal string GetDRCSMapPath(string dirPath)
        {
            return Path.Combine(dirPath, "drcs_map.txt");
        }

        private string GetProfileDirectoryPath()
        {
            return Path.GetFullPath("profile");
        }

        private string GetProfilePath(string dirpath, string name)
        {
            return Path.Combine(dirpath, name + ".profile");
        }
        #endregion

        public void Finish()
        {
            // Finishはスタブの接続を切るためのインターフェースなので
            // サーバ本体では使われない
            throw new NotImplementedException();
        }

        private void SetScheduleParam(bool enable, int numGPU, int[] maxGPU)
        {
            ResourceManager.SetGPUResources(numGPU, maxGPU);
            scheduledQueue.SetGPUResources(numGPU, maxGPU);
            scheduledQueue.EnableResourceScheduling = enable;
        }

        private void UpdateFromVersion0()
        {
            // DRCS文字の並びを変更する //
            int NextVersion = 1;

            if (AppData_.Version < NextVersion)
            {
                drcsManager.UpdateFromOldVersion();

                // ログファイルを移行
                string path = GetHistoryFilePathV1();
                if (File.Exists(path))
                {
                    try
                    {
                        using (FileStream fs = new FileStream(path, FileMode.Open))
                        {
                            var s = new DataContractSerializer(typeof(LogData));
                            var data = (LogData)s.ReadObject(fs);
                            if (data.Items != null)
                            {
                                var file = new DataFile<LogItem>(GetHistoryFilePathV2());
                                file.Delete();
                                file.Add(data.Items);
                            }
                        }
                        File.Delete(path);
                    }
                    catch (IOException e)
                    {
                        Util.AddLog("ログファイルの移行に失敗", e);
                    }
                }

                // 現在バージョンに更新
                AppData_.Version = NextVersion;

                // 起動処理で落ちると２重に処理することになるので、
                // ここで設定ファイルに書き込んでおく
                SaveAppData();
            }
        }

        private void UpdateFromVersion1()
        {
            // uiStateを別ファイル化する //
            int NextVersion = 2;

            if (AppData_.Version < NextVersion)
            {
#pragma warning disable 0618
                UIState_ = AppData_.uiState;
                AppData_.uiState = null;
#pragma warning restore 0618
                SaveUIState();
                LoadUIState();

                // 現在バージョンに更新
                AppData_.Version = NextVersion;

                // 起動処理で落ちると２重に処理することになるので、
                // ここで設定ファイルに書き込んでおく
                SaveAppData();
            }
        }

        private void UpdateFromVersion2()
        {
            // LogoPending自動補完設定を追加 //
            int NextVersion = 3;

            if (AppData_.Version < NextVersion)
            {
                if (AppData_.setting != null)
                {
                    AppData_.setting.AutoLogoPendingDisabled = false;
                    AppData_.setting.AutoLogoPendingDivX = 5;
                    AppData_.setting.AutoLogoPendingDivY = 5;
                    AppData_.setting.AutoLogoPendingSearchFrames = 10000;
                    AppData_.setting.AutoLogoPendingBlockSize = 32;
                    AppData_.setting.AutoLogoPendingThreshold = 12;
                    AppData_.setting.AutoLogoPendingMarginX = 6;
                    AppData_.setting.AutoLogoPendingMarginY = 6;
                    AppData_.setting.AutoLogoPendingThreadN = 0;
                    AppData_.setting.AutoLogoPendingDetailedDebug = false;
                }

                // 現在バージョンに更新
                AppData_.Version = NextVersion;

                // 起動処理で落ちると２重に処理することになるので、
                // ここで設定ファイルに書き込んでおく
                SaveAppData();
            }
        }

        private void UpdateFromVersion3()
        {
            // 旧デフォルト(1/4, 20000f, margin 4x4)を新デフォルトへ移行 //
            int NextVersion = 4;

            if (AppData_.Version < NextVersion)
            {
                if (AppData_.setting != null &&
                    AppData_.setting.AutoLogoPendingDivX == 4 &&
                    AppData_.setting.AutoLogoPendingDivY == 4 &&
                    AppData_.setting.AutoLogoPendingSearchFrames == 20000 &&
                    AppData_.setting.AutoLogoPendingBlockSize == 32 &&
                    AppData_.setting.AutoLogoPendingThreshold == 12 &&
                    AppData_.setting.AutoLogoPendingMarginX == 4 &&
                    AppData_.setting.AutoLogoPendingMarginY == 4 &&
                    AppData_.setting.AutoLogoPendingThreadN == 0 &&
                    AppData_.setting.AutoLogoPendingDetailedDebug == false)
                {
                    AppData_.setting.AutoLogoPendingDivX = 5;
                    AppData_.setting.AutoLogoPendingDivY = 5;
                    AppData_.setting.AutoLogoPendingSearchFrames = 10000;
                    AppData_.setting.AutoLogoPendingMarginX = 6;
                    AppData_.setting.AutoLogoPendingMarginY = 6;
                }

                AppData_.Version = NextVersion;
                SaveAppData();
            }
        }

        private void UpdateFromOldVersion()
        {
            // 古いバージョンからのアップデート処理
            UpdateFromVersion0();
            UpdateFromVersion1();
            UpdateFromVersion2();
            UpdateFromVersion3();
        }

        #region メッセージ出力
        private Task doNotify(int id, string message, Exception e, bool error, bool log)
        {
            if (log)
            {
                Util.AddLog(id, message, e);
            }
            return Client?.OnOperationResult(new OperationResult()
            {
                IsFailed = error,
                Message = Util.ErrorMessage(id, message, e),
                StackTrace = e?.StackTrace
            });
        }

        internal Task NotifyMessage(int id, string message, bool log)
        {
            return doNotify(id, message, null, false, log);
        }

        internal Task NotifyMessage(string message, bool log)
        {
            return doNotify(-1, message, null, false, log);
        }

        internal Task NotifyError(int id, string message, bool log)
        {
            return doNotify(id, message, null, true, log);
        }

        internal Task NotifyError(string message, bool log)
        {
            return doNotify(-1, message, null, true, log);
        }

        internal Task FatalError(int id, string message, Exception e)
        {
            return doNotify(id, message, e, true, true);
        }

        internal Task FatalError(string message, Exception e)
        {
            return doNotify(-1, message, e, true, true);
        }
        #endregion

        private static readonly HashSet<string> AutoPathExcludedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "wwwroot",
            "plugins64",
            "7z",
            "cmd",
        };

        private static IEnumerable<string> EnumerateAutoPathSearchDirectories(string basePath)
        {
            yield return basePath;

            var currentDirectories = new[] { basePath };
            for (int depth = 0; depth < 2; depth++)
            {
                var nextDirectories = new List<string>();
                foreach (var currentDirectory in currentDirectories)
                {
                    foreach (var directory in Directory.EnumerateDirectories(currentDirectory))
                    {
                        var directoryName = Path.GetFileName(directory);
                        if (AutoPathExcludedDirectories.Contains(directoryName) ||
                            directoryName.StartsWith(".", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        yield return directory;
                        nextDirectories.Add(directory);
                    }
                }
                currentDirectories = nextDirectories.ToArray();
            }
        }

        private static string GetExePath(string basePath, string pattern, bool recursive = false)
        {
            IEnumerable<string> paths = recursive
                ? Directory.GetFiles(basePath, "*", System.IO.SearchOption.AllDirectories)
                : EnumerateAutoPathSearchDirectories(basePath).SelectMany(
                    directory => Directory.GetFiles(directory, "*", System.IO.SearchOption.TopDirectoryOnly));
            foreach (var path in paths)
            {
                var fname = Path.GetFileName(path);
                if (fname.StartsWith(pattern)
                    && (!Util.IsServerWindows() || fname.EndsWith(".exe"))
                    && IsExecutableByCurrentUser(path))
                {
                    return path;
                }
            }
            if (Util.IsServerLinux())
            {
                // PATH環境変数を参照して、パスを探す
                var path = Environment.GetEnvironmentVariable("PATH");
                foreach (var p in path.Split(':'))
                {
                    var fullPath = Path.Combine(p, pattern);
                    if (IsExecutableByCurrentUser(fullPath))
                    {
                        return pattern;
                    }
                }
            }
            return null;
        }

        struct EncodeExeFileInfo
        {
            public string Path;
            public Version Version;
        }

        private static string GetEncoderExePath(string basePath, EncoderType type)
        {
            string pattern = "";
            switch (type)
            {
                case EncoderType.x264:
                    pattern = "x264";
                    break;
                case EncoderType.x265:
                    pattern = "x265";
                    break;
                case EncoderType.SVTAV1:
                    pattern = "SvtAv1EncApp";
                    break;
                case EncoderType.x262:
                    pattern = "x262";
                    break;
                default:
                    return null;
            }
            var exeList = new List<EncodeExeFileInfo>();
            foreach (var path in Directory.GetFiles(basePath))
            {
                var fname = Path.GetFileName(path);
                if (fname.StartsWith(pattern) && fname.EndsWith(".exe"))
                {
                    // バージョンを取得してリストに追加する
                    Version version = null;
                    if (type == EncoderType.SVTAV1)
                    {
                        // SVT-AV1はファイル名を優先し、解析できない場合だけ実行して確認する
                        version = SvtAv1Version.GetVersion(path);
                    }
                    else
                    {
                        try
                        {
                            var versionStr = FileVersionInfo.GetVersionInfo(path).FileVersion;
                            version = EncoderExeVersion.ParseFileVersion(versionStr, type);
                        }
                        catch (Exception)
                        {
                            // バージョンリソースを読み出せない実行ファイルもファイル名による判定を試す
                        }
                        if (version == null)
                        {
                            // バージョン情報が取得できない場合はファイル名から取得
                            version = EncoderExeVersion.ParseFilename(fname, type);
                        }
                    }
                    exeList.Add(new EncodeExeFileInfo() { Path = path, Version = version });
                }
            }
            // exeList内のバージョン情報を比較して最新のものを返す
            var maxVersion = new Version(0, 0, 0, 0);
            string maxPath = null;
            foreach (var exe in exeList)
            {
                if (exe.Version == null)
                {
                    continue;
                }
                if (exe.Version.CompareTo(maxVersion) > 0)
                {
                    maxVersion = exe.Version;
                    maxPath = exe.Path;
                }
            }
            if (maxPath == null && exeList.Count > 0)
            {
                //nullの場合は、exeListの先頭のものを返す
                maxPath = exeList[0].Path;
            }
            if (string.IsNullOrEmpty(maxPath))
            {
                return GetExePath(basePath, pattern);
            }
            return maxPath;
        }
        private string GetBasePath()
        {
            return System.AppContext.BaseDirectory; // Path.GetDirectoryName(GetType().Assembly.Location);;
        }

        private Setting SetDefaultPath(Setting setting)
        {
            string exeDefaultAppendix = Util.IsServerWindows() ? ".exe" : "";
            string basePath = GetBasePath();
            if (string.IsNullOrEmpty(setting.AmatsukazePath))
            {
                setting.AmatsukazePath = Path.Combine(basePath, "AmatsukazeCLI" + exeDefaultAppendix);
            }
            if (string.IsNullOrEmpty(setting.X264Path))
            {
                setting.X264Path = GetEncoderExePath(basePath, EncoderType.x264);
            }
            if (string.IsNullOrEmpty(setting.X265Path))
            {
                setting.X265Path = GetEncoderExePath(basePath, EncoderType.x265);
            }
            if (string.IsNullOrEmpty(setting.SVTAV1Path))
            {
                setting.SVTAV1Path = GetEncoderExePath(basePath, EncoderType.SVTAV1);
            }
            if (string.IsNullOrEmpty(setting.X262Path))
            {
                setting.X262Path = GetEncoderExePath(basePath, EncoderType.x262);
            }
            if (string.IsNullOrEmpty(setting.QSVEncPath))
            {
                setting.QSVEncPath = GetExePath(basePath, "qsvencc");
            }
            if (string.IsNullOrEmpty(setting.NVEncPath))
            {
                setting.NVEncPath = GetExePath(basePath, "nvencc");
            }
            if (string.IsNullOrEmpty(setting.VCEEncPath))
            {
                setting.VCEEncPath = GetExePath(basePath, "vceencc");
            }
            if (string.IsNullOrEmpty(setting.MuxerPath))
            {
                setting.MuxerPath = (Util.IsServerWindows()) 
                    ? Path.Combine(basePath, "muxer" + exeDefaultAppendix)
                    : GetExePath(basePath, "muxer");
            }
            if (string.IsNullOrEmpty(setting.MKVMergePath))
            {
                setting.MKVMergePath = (Util.IsServerWindows())
                    ? Path.Combine(basePath, "mkvmerge" + exeDefaultAppendix)
                    : GetExePath(basePath, "mkvmerge");
            }
            if (string.IsNullOrEmpty(setting.MP4BoxPath))
            {
                setting.MP4BoxPath = (Util.IsServerWindows())
                    ? Path.Combine(basePath, "mp4box" + exeDefaultAppendix)
                    : GetExePath(basePath, "MP4Box");
            }
            if (string.IsNullOrEmpty(setting.TimelineEditorPath))
            {
                setting.TimelineEditorPath = (Util.IsServerWindows())
                    ? Path.Combine(basePath, "timelineeditor" + exeDefaultAppendix)
                    : GetExePath(basePath, "timelineeditor");
            }
            if (string.IsNullOrEmpty(setting.ChapterExePath))
            {
                setting.ChapterExePath = GetExePath(basePath, "chapter_exe");
            }
            if (string.IsNullOrEmpty(setting.JoinLogoScpPath))
            {
                setting.JoinLogoScpPath = GetExePath(basePath, "join_logo_scp");
            }
            if (string.IsNullOrEmpty(setting.TsReadExPath))
            {
                setting.TsReadExPath = GetExePath(basePath, "tsreadex");
            }
            if (string.IsNullOrEmpty(setting.B24ToVttPath))
            {
                setting.B24ToVttPath = GetExePath(basePath, "b24tovtt");
            }
            if (string.IsNullOrEmpty(setting.PsisiarcPath))
            {
                setting.PsisiarcPath = GetExePath(basePath, "psisiarc");
            }
            if (string.IsNullOrEmpty(setting.WhisperPath))
            {
                setting.WhisperPath = GetExePath(basePath, "faster-whisper", true);
                if (string.IsNullOrEmpty(setting.WhisperPath))
                {
                    setting.WhisperPath = GetExePath(basePath, "whisper-cli", true);
                }
            }
            if (string.IsNullOrEmpty(setting.TsReplacePath))
            {
                setting.TsReplacePath = GetExePath(basePath, "tsreplace");
            }
            if (string.IsNullOrEmpty(setting.FdkaacPath))
            {
                setting.FdkaacPath = GetExePath(basePath, "fdkaac");
            }
            if (string.IsNullOrEmpty(setting.OpusEncPath))
            {
                setting.OpusEncPath = GetExePath(basePath, "opusenc");
            }
            if (string.IsNullOrEmpty(setting.NicoConvASSPath))
            {
                // NicoConvASS は Windows でのみ使用する
                if (!Util.IsServerLinux())
                    setting.NicoConvASSPath = GetExePath(basePath, "NicoConvASS");
            }
            // nicojk_assは exe_files/nicojk_ass(.exe) に置く。
            // 古い版の設定は nicojk_ass.py(実行モジュールと同じフォルダ、または nicojk_ass/ の下)や nicojk_ass/nicojk_ass(.exe) を指しているので、
            // そのファイルがなくなっていれば新しい既定値に直す。
            var nicoJKAssExeName = Util.IsServerWindows() ? "nicojk_ass.exe" : "nicojk_ass";
            var nicoJKAssDefaultPath = Path.Combine(basePath, nicoJKAssExeName);
            if (!string.IsNullOrEmpty(setting.NicoJKAssPath)
                && !File.Exists(setting.NicoJKAssPath)
                && File.Exists(nicoJKAssDefaultPath))
            {
                var pathComparison = Util.IsServerWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                var fullPath = Path.GetFullPath(setting.NicoJKAssPath);
                if (string.Equals(fullPath, Path.GetFullPath(Path.Combine(basePath, "nicojk_ass.py")), pathComparison)
                    || string.Equals(fullPath, Path.GetFullPath(Path.Combine(basePath, "nicojk_ass", "nicojk_ass.py")), pathComparison)
                    || string.Equals(fullPath, Path.GetFullPath(Path.Combine(basePath, "nicojk_ass", nicoJKAssExeName)), pathComparison))
                {
                    setting.NicoJKAssPath = nicoJKAssDefaultPath;
                }
            }
            if (string.IsNullOrEmpty(setting.NicoJKAssPath))
            {
                if (File.Exists(nicoJKAssDefaultPath))
                    setting.NicoJKAssPath = nicoJKAssDefaultPath;
            }
            if (string.IsNullOrEmpty(setting.SCRenamePath))
            {
                setting.SCRenamePath = GetExePath(basePath, "SCRename", true);
            }
            return setting;
        }

        private static void NormalizeTrimAdjustSettings(Setting setting)
        {
            setting.TrimAdjustPreviewScaleMode = NormalizeTrimAdjustPreviewScaleMode(setting.TrimAdjustPreviewScaleMode);
            setting.TrimAdjustShortcutPrevEditPoint = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutPrevEditPoint, "ArrowUp");
            setting.TrimAdjustShortcutBack4 = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutBack4, "Alt+ArrowLeft");
            setting.TrimAdjustShortcutBack3 = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutBack3, "Shift+ArrowLeft");
            setting.TrimAdjustShortcutBack2 = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutBack2, "Ctrl+ArrowLeft");
            setting.TrimAdjustShortcutBack1 = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutBack1, "ArrowLeft");
            setting.TrimAdjustShortcutForward1 = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutForward1, "ArrowRight");
            setting.TrimAdjustShortcutForward2 = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutForward2, "Ctrl+ArrowRight");
            setting.TrimAdjustShortcutForward3 = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutForward3, "Shift+ArrowRight");
            setting.TrimAdjustShortcutForward4 = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutForward4, "Alt+ArrowRight");
            setting.TrimAdjustShortcutNextEditPoint = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutNextEditPoint, "ArrowDown");
            setting.TrimAdjustShortcutToggleEditPoint = NormalizeTrimAdjustShortcut(setting.TrimAdjustShortcutToggleEditPoint, "Space");

            setting.TrimAdjustMoveFramesBack4 = NormalizeTrimAdjustMoveFrames(setting.TrimAdjustMoveFramesBack4, 900);
            setting.TrimAdjustMoveFramesBack3 = NormalizeTrimAdjustMoveFrames(setting.TrimAdjustMoveFramesBack3, 450);
            setting.TrimAdjustMoveFramesBack2 = NormalizeTrimAdjustMoveFrames(setting.TrimAdjustMoveFramesBack2, 300);
            setting.TrimAdjustMoveFramesForward2 = NormalizeTrimAdjustMoveFrames(setting.TrimAdjustMoveFramesForward2, 300);
            setting.TrimAdjustMoveFramesForward3 = NormalizeTrimAdjustMoveFrames(setting.TrimAdjustMoveFramesForward3, 450);
            setting.TrimAdjustMoveFramesForward4 = NormalizeTrimAdjustMoveFrames(setting.TrimAdjustMoveFramesForward4, 900);
        }

        private static string NormalizeTrimAdjustShortcut(string value, string defaultValue)
        {
            return string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();
        }

        private static int NormalizeTrimAdjustPreviewScaleMode(int value)
        {
            return value == 0 || value == 1 || value == 2 ? value : 1;
        }

        private static int NormalizeTrimAdjustMoveFrames(int value, int defaultValue)
        {
            return value > 0 ? value : defaultValue;
        }

        // tsreplaceの先頭に追加する準備区間の長さ(ms)
        private const int TsreplaceStartupPrerollMs = 1500;
        private const int AutoLogoPendingDefaultDivX = 5;
        private const int AutoLogoPendingDefaultDivY = 5;
        private const int AutoLogoPendingDefaultSearchFrames = 10000;
        private const int AutoLogoPendingDefaultBlockSize = 32;
        private const int AutoLogoPendingDefaultThreshold = 12;
        private const int AutoLogoPendingDefaultMarginX = 6;
        private const int AutoLogoPendingDefaultMarginY = 6;
        private const int AutoLogoPendingDefaultThreadN = 0;
        private const bool AutoLogoPendingDefaultDetailedDebug = false;

        private static void NormalizeAutoLogoPendingSettings(Setting setting)
        {
            if (setting == null)
            {
                return;
            }

            if (setting.AutoLogoPendingDivX <= 0)
            {
                setting.AutoLogoPendingDivX = AutoLogoPendingDefaultDivX;
            }
            if (setting.AutoLogoPendingDivY <= 0)
            {
                setting.AutoLogoPendingDivY = AutoLogoPendingDefaultDivY;
            }
            if (setting.AutoLogoPendingSearchFrames <= 0)
            {
                setting.AutoLogoPendingSearchFrames = AutoLogoPendingDefaultSearchFrames;
            }
            if (setting.AutoLogoPendingBlockSize <= 0)
            {
                setting.AutoLogoPendingBlockSize = AutoLogoPendingDefaultBlockSize;
            }
            if (setting.AutoLogoPendingThreshold <= 0)
            {
                setting.AutoLogoPendingThreshold = AutoLogoPendingDefaultThreshold;
            }
            if (setting.AutoLogoPendingMarginX < 0)
            {
                setting.AutoLogoPendingMarginX = AutoLogoPendingDefaultMarginX;
            }
            if (setting.AutoLogoPendingMarginY < 0)
            {
                setting.AutoLogoPendingMarginY = AutoLogoPendingDefaultMarginY;
            }
            if (setting.AutoLogoPendingThreadN < 0)
            {
                setting.AutoLogoPendingThreadN = AutoLogoPendingDefaultThreadN;
            }
        }

        private static void NormalizeUpdateSettings(Setting setting)
        {
            if (setting == null)
            {
                return;
            }
            if (setting.UpdateCheckIntervalHours <= 0)
            {
                setting.UpdateCheckIntervalHours = 24;
            }
            setting.UpdateDisabledTargets ??= new List<string>();
            setting.UpdateProxy ??= string.Empty;
        }

        private Setting GetDefaultSetting()
        {
            var setting = SetDefaultPath(new Setting()
            {
                NumParallel = 1,
                NumParallelLogoAnalysis = 0,
                DeleteOldLogsDays = 180,
                AutoLogoPendingDisabled = false,
                DeleteTaskWorkDirOnQueueRemove = false,
                UpdateCheckEnabled = true,
                UpdateCheckIntervalHours = 24,
                UpdateDisabledTargets = new List<string>(),
                UpdateProxy = string.Empty
            });
            NormalizeTrimAdjustSettings(setting);
            NormalizeAutoLogoPendingSettings(setting);
            NormalizeUpdateSettings(setting);
            return setting;
        }



        private void LoadAppData()
        {
            string path = GetSettingFilePath();
            if (File.Exists(path) == false)
            {
                AppData_ = new AppData();
            }
            else
            {
                using (FileStream fs = new FileStream(path, FileMode.Open))
                {
                    var s = new DataContractSerializer(typeof(AppData));
                    AppData_ = (AppData)s.ReadObject(fs);
                }
            }
            if (AppData_.setting == null)
            {
                AppData_.setting = GetDefaultSetting();
            }
            if(string.IsNullOrWhiteSpace(AppData_.setting.WorkPath) ||
                Directory.Exists(AppData_.setting.WorkPath) == false)
            {
                // 一時フォルダにアクセスできないときは、デフォルト一時フォルダを設定
                AppData_.setting.WorkPath = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
            }
            if (AppData_.setting.NumGPU == 0)
            {
                AppData_.setting.NumGPU = 1;
            }
            if (AppData_.setting.MaxGPUResources == null ||
                AppData_.setting.MaxGPUResources.Length < ResourceManager.MAX_GPU)
            {
                AppData_.setting.MaxGPUResources = Enumerable.Repeat(100, ResourceManager.MAX_GPU).ToArray();
            }
            if (AppData_.setting.RunHours == null)
            {
                AppData_.setting.RunHours = Enumerable.Repeat(true, 24).ToArray();
            }
            if (AppData_.setting.DeleteOldLogsDays < 0)
            {
                AppData_.setting.DeleteOldLogsDays = 180;
            }
            NormalizeTrimAdjustSettings(AppData_.setting);
            NormalizeAutoLogoPendingSettings(AppData_.setting);
            NormalizeUpdateSettings(AppData_.setting);
            if (AppData_.scriptData == null)
            {
                AppData_.scriptData = new MakeScriptData();
            }
            ServerSupport.SetDefaultLaunchUserForScript(AppData_.scriptData);
            if (AppData_.services == null)
            {
                AppData_.services = new ServiceSetting();
            }
            if (AppData_.services.ServiceMap == null)
            {
                AppData_.services.ServiceMap = new Dictionary<int, ServiceSettingElement>();
            }
            if(AppData_.finishSetting == null)
            {
                AppData_.finishSetting = new FinishSetting();
            }
            if (!Util.IsServerWindows() && AppData_.finishSetting.Action == FinishAction.ExitApplication)
            {
                AppData_.finishSetting.Action = FinishAction.None;
            }
            if(AppData_.finishSetting.Seconds <= 0)
            {
                AppData_.finishSetting.Seconds = 45;
            }
        }

        private void SaveAppData()
        {
            string path = GetSettingFilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (FileStream fs = new FileStream(path, FileMode.Create))
            {
                var s = new DataContractSerializer(typeof(AppData));
                s.WriteObject(fs, AppData_);
            }
        }

        private void LoadUIState()
        {
            string path = GetUIStateFilePath();
            if (File.Exists(path) == false)
            {
                UIState_ = new  UIState();
            }
            else
            {
                using (FileStream fs = new FileStream(path, FileMode.Open))
                {
                    var s = new DataContractSerializer(typeof(UIState));
                    UIState_ = (UIState)s.ReadObject(fs);
                }
            }
            if(UIState_ == null)
            {
                UIState_ = new UIState();
            }
            if (UIState_.OutputPathHistory == null)
            {
                UIState_.OutputPathHistory = new List<string>();
            }
            OutPathHistory.Clear();
            foreach (var item in UIState_.OutputPathHistory)
            {
                OutPathHistory.Add(item);
            }
            UIState_.OutputPathHistory = OutPathHistory.ToList();
        }

        private void SaveUIState()
        {
            string path = GetUIStateFilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (FileStream fs = new FileStream(path, FileMode.Create))
            {
                var s = new DataContractSerializer(typeof(UIState));
                s.WriteObject(fs, UIState_);
            }
        }

        [DataContract]
        public class AutoSelectData
        {
            [DataMember]
            public List<AutoSelectProfile> Profiles { get; set; }
        }

        private void LoadAutoSelectData()
        {
            string path = GetAutoSelectFilePath();
            if (File.Exists(path) == false)
            {
                return;
            }
            using (FileStream fs = new FileStream(path, FileMode.Open))
            {
                var s = new DataContractSerializer(typeof(AutoSelectData));
                try
                {
                    var data = (AutoSelectData)s.ReadObject(fs);
                    autoSelects.Clear();
                    foreach (var profile in data.Profiles)
                    {
                        foreach (var cond in profile.Conditions)
                        {
                            if (cond.ContentConditions == null)
                            {
                                cond.ContentConditions = new List<GenreItem>();
                            }
                            if (cond.ServiceIds == null)
                            {
                                cond.ServiceIds = new List<int>();
                            }
                            if (cond.VideoSizes == null)
                            {
                                cond.VideoSizes = new List<VideoSizeCondition>();
                            }
                        }
                        autoSelects.Add(profile.Name, profile);
                    }
                }
                catch(Exception e)
                {
                    FatalError("自動選択プロファイルを読み込めませんでした", e);
                }
            }
        }

        private void SaveAutoSelectData()
        {
            string path = GetAutoSelectFilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (FileStream fs = new FileStream(path, FileMode.Create))
            {
                var s = new DataContractSerializer(typeof(AutoSelectData));
                s.WriteObject(fs, new AutoSelectData()
                {
                    Profiles = autoSelects.Values.ToList()
                });
            }
        }

        private ProfileSetting ReadProfile(string filepath)
        {
            using (FileStream fs = new FileStream(filepath, FileMode.Open))
            {
                var s = new DataContractSerializer(typeof(ProfileSetting));
                var profile = (ProfileSetting)s.ReadObject(fs);
                return ServerSupport.NormalizeProfile(profile);
            }
        }

        private void SaveProfile(string filepath, ProfileSetting profile)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filepath));
            using (FileStream fs = new FileStream(filepath, FileMode.Create))
            {
                var s = new DataContractSerializer(typeof(ProfileSetting));
                s.WriteObject(fs, profile);
            }
        }

        internal Task AddEncodeLog(LogItem item)
        {
            try
            {
                logData.Items.Add(item);
                logFile.Add(new List<LogItem>() { item });
                drcsManager.AddLogFile(GetLogFileBase(item.EncodeStartDate) + ".txt",
                    item.SrcPath, item.EncodeFinishDate);
                return Client.OnUIData(new UIData()
                {
                    LogItem = item
                });
            }
            catch (IOException e)
            {
                Util.AddLog("ログファイル書き込み失敗", e);
            }
            return Task.FromResult(0);
        }

        internal Task AddCheckLog(CheckLogItem item)
        {
            try
            {
                checkLogData.Items.Add(item);
                checkLogFile.Add(new List<CheckLogItem>() { item });
                drcsManager.AddLogFile(GetCheckLogFileBase(item.CheckStartDate) + ".txt",
                    item.SrcPath, item.CheckStartDate);
                return Client.OnUIData(new UIData()
                {
                    CheckLogItem = item
                });
            }
            catch (IOException e)
            {
                Util.AddLog("ログファイル書き込み失敗", e);
            }
            return Task.FromResult(0);
        }

        private void DeleteOldLogFile()
        {
            if (!AppData_.setting.DeleteOldLogs) return;

            // 現在の日付を取得する
            var now = DateTime.Now.Date;

            for (int i = logData.Items.Count - 1; i >= 0; i--)
            {
                if (logData.Items[i].EncodeStartDate.Date <= now.AddDays(-AppData_.setting.DeleteOldLogsDays))
                {
                    string logpath = GetLogFileBase(logData.Items[i].EncodeStartDate) + ".txt";
                    if (File.Exists(logpath))
                    {
                        try
                        {
                            File.Delete(logpath);
                        }
                        catch (Exception e)
                        {
                            Util.AddLog("ログファイル " + logpath + " の削除に失敗", e);
                        }
                    }
                    string jsonpath = GetLogFileBase(logData.Items[i].EncodeStartDate) + ".json";
                    if (File.Exists(jsonpath))
                    {
                        try
                        {
                            File.Delete(jsonpath);
                        }
                        catch (Exception e)
                        {
                            Util.AddLog("ログファイル " + jsonpath + " の削除に失敗", e);
                        }
                    }
                    logData.Items.RemoveAt(i);
                }
            }
            // 現在のリストを上書き保存する
            logFile.Save(logData.Items);

            for (int i = checkLogData.Items.Count - 1; i >= 0; i--)
            {
                if (checkLogData.Items[i].CheckStartDate.Date <= now.AddDays(-AppData_.setting.DeleteOldLogsDays))
                {
                    string logpath = GetCheckLogFileBase(checkLogData.Items[i].CheckStartDate) + ".txt";
                    if (File.Exists(logpath))
                    {
                        try
                        {
                            File.Delete(logpath);
                        }
                        catch (Exception e)
                        {
                            Util.AddLog("ログファイル " + logpath + " の削除に失敗", e);
                        }
                    }
                    checkLogData.Items.RemoveAt(i);
                }
            }
            // 現在のリストを上書き保存する
            checkLogFile.Save(checkLogData.Items);
        }

        internal static string GetEncoderPath(EncoderType encoderType, Setting setting)
        {
            if (encoderType == EncoderType.x264)
            {
                return setting.X264Path;
            }
            else if (encoderType == EncoderType.x265)
            {
                return setting.X265Path;
            }
            else if (encoderType == EncoderType.QSVEnc)
            {
                return setting.QSVEncPath;
            }
            else if (encoderType == EncoderType.NVEnc)
            {
                return setting.NVEncPath;
            }
            else if (encoderType == EncoderType.VCEEnc)
            {
                return setting.VCEEncPath;
            }
            else if (encoderType == EncoderType.x262)
            {
                return setting.X262Path;
            }
            else
            {
                return setting.SVTAV1Path;
            }
        }

        private string GetEncoderOption(ProfileSetting profile)
        {
            if (profile.EncoderType == EncoderType.x264)
            {
                return profile.X264Option;
            }
            else if (profile.EncoderType == EncoderType.x265)
            {
                return profile.X265Option;
            }
            else if (profile.EncoderType == EncoderType.QSVEnc)
            {
                return profile.QSVEncOption;
            }
            else if (profile.EncoderType == EncoderType.NVEnc)
            {
                return profile.NVEncOption;
            }
            else if (profile.EncoderType == EncoderType.VCEEnc)
            {
                return profile.VCEEncOption;
            }
            else if (profile.EncoderType == EncoderType.x262)
            {
                return profile.X262Option;
            }
            else
            {
                return profile.SVTAV1Option;
            }
        }

        private string GetEncoderName(EncoderType encoderType)
        {
            if (encoderType == EncoderType.x264)
            {
                return "x264";
            }
            else if (encoderType == EncoderType.x265)
            {
                return "x265";
            }
            else if (encoderType == EncoderType.QSVEnc)
            {
                return "QSVEnc";
            }
            else if (encoderType == EncoderType.NVEnc)
            {
                return "NVEnc";
            }
            else if (encoderType == EncoderType.VCEEnc)
            {
                return "VCEEnc";
            }
            else if (encoderType == EncoderType.x262)
            {
                return "x262";
            }
            else
            {
                return "SVT-AV1";
            }
        }

        private static string GetAudioEncoderPath(AudioEncoderType encoderType, Setting setting)
        {
            if (encoderType == AudioEncoderType.NeroAac)
            {
                return setting.NeroAacEncPath;
            }
            else if (encoderType == AudioEncoderType.Qaac)
            {
                return setting.QaacPath;
            }
            else if (encoderType == AudioEncoderType.Fdkaac)
            {
                return setting.FdkaacPath;
            }
            else
            {
                return setting.OpusEncPath;
            }
        }

        private string GetAudioEncoderOption(ProfileSetting profile)
        {
            if (profile.AudioEncoderType == AudioEncoderType.NeroAac)
            {
                return profile.NeroAacOption;
            }
            else if (profile.AudioEncoderType == AudioEncoderType.Qaac)
            {
                return profile.QaacOption;
            }
            else if (profile.AudioEncoderType == AudioEncoderType.Fdkaac)
            {
                return profile.FdkaacOption;
            }
            else
            {
                return profile.OpusEncOption;
            }
        }

        private string GetAudioEncoderName(AudioEncoderType encoderType)
        {
            if (encoderType == AudioEncoderType.NeroAac)
            {
                return "neroAac";
            }
            else if (encoderType == AudioEncoderType.Qaac)
            {
                return "qaac";
            }
            else if (encoderType == AudioEncoderType.Fdkaac)
            {
                return "fdkaac";
            }
            else
            {
                return "opusenc";
            }
        }

        // アニメ(ARIBのジャンル大分類7)で、プロファイルが別放送のコメントを使う設定のときの--nicojk-altの値
        internal static string GetNicoJKAltMode(ProfileSetting profile, IEnumerable<GenreItem> genre)
        {
            if (!profile.EnableNicoJK || profile.NicoJKReferenceMode is not (1 or 2)) return null;
            if (genre?.Any(g => g.Space == (int)GenreSpace.ARIB && g.Level1 == 7) != true) return null;
            return profile.NicoJKReferenceMode == 1 ? "replace" : "merge";
        }

        // 実況の変換ツールの引数。WindowsでNicoConvASSを設定していればNicoConvASSを使う。
        // 別放送のコメントはnicojk_assだけが対応するので、使う設定ならNicoConvASSのときもnicojk_assを渡す
        // (CLIは、通常の取得をNicoConvASSで行い、別放送のコメントにnicojk_assを使う。手動の指定の有無はCLIが見る)。
        internal static string GetNicoJKToolArguments(bool isWindows, string nicoConvAssPath, string nicoJKAssPath, string nicoJKAlt, string programTitle = null)
        {
            var useNicoConvAss = isWindows && !string.IsNullOrEmpty(nicoConvAssPath);
            var useAlt = !string.IsNullOrEmpty(nicoJKAlt) && (!useNicoConvAss || !string.IsNullOrEmpty(nicoJKAssPath));
            var sb = new StringBuilder();
            if (useAlt)
            {
                sb.Append(" --nicojk-alt ").Append(nicoJKAlt);
                if (!string.IsNullOrEmpty(programTitle))
                {
                    sb.Append(" --nicojk-program-title \"")
                        .Append(programTitle.Replace('"', ' ').Replace('\\', ' ')).Append('"');
                }
            }
            if (useNicoConvAss)
            {
                sb.Append(" --nicoass \"").Append(nicoConvAssPath).Append("\"");
            }
            if (!useNicoConvAss || useAlt)
            {
                sb.Append(" --nicojkass \"").Append(nicoJKAssPath).Append("\"");
            }
            return sb.ToString();
        }

        internal static string GetNicoJKProgramStartArgument(bool enabled, DateTime programStart)
        {
            if (!enabled || programStart <= new DateTime(2000, 1, 1)) return "";
            // EITの年月日時分秒は実行環境のタイムゾーンにかかわらずJSTとして扱う。
            var jst = DateTime.SpecifyKind(programStart, DateTimeKind.Unspecified);
            var unixTime = new DateTimeOffset(jst, TimeSpan.FromHours(9)).ToUnixTimeSeconds();
            return " --nicojk-program-start " + unixTime.ToString(CultureInfo.InvariantCulture);
        }

        private static void AppendTsAnalysisArgs(StringBuilder sb, ProfileSetting profile, bool loadV2)
        {
            string[] decoderNames = new string[] { "default", "QSV", "CUVID" };
            if (!loadV2)
            {
                decoderNames[1] = "default";
            }
            if (profile.Mpeg2Decoder != DecoderType.Default)
            {
                sb.Append("  --mpeg2decoder ");
                sb.Append(decoderNames[(int)profile.Mpeg2Decoder]);
            }

            if (profile.H264Deocder != DecoderType.Default)
            {
                sb.Append("  --h264decoder ");
                sb.Append(decoderNames[(int)profile.H264Deocder]);
            }

            if (profile.HEVCDecoder != DecoderType.Default)
            {
                sb.Append("  --hevcdecoder ");
                sb.Append(decoderNames[(int)profile.HEVCDecoder]);
            }
            if(profile.EnablePmtCut)
            {
                sb.Append(" --pmt-cut ")
                    .Append(profile.PmtCutHeadRate / 100)
                    .Append(":")
                    .Append(profile.PmtCutTailRate / 100);
            }
        }

        internal string MakeAmatsukazeArgs(
            ProcMode mode,
            ProfileSetting profile,
            Setting setting, string workPath,
            bool isGeneric,
            string src, string srcOrg, string dst, string json,
            VideoStreamFormat streamFormat,
            int serviceId, string[] logofiles,
            bool ignoreNoLogo, string jlscommand, string jlsopt, string ceopt, string trimavs, string divfile, string resumeDir, string analysisCachePath, string batDir,
            string inHandle, string outHandle, int pid, DateTime programStart = default, string nicoJKAlt = null, string programTitle = null)
        {
            if (!mode.IsAnalysisOnly() && mode != ProcMode.DrcsCheck && profile != null)
            {
                CheckDoubleDeinterlace(profile);
            }
            StringBuilder sb = new StringBuilder();
            // CLI省略時はsplitなので、既存プロファイルも含めて常に設定を明示する。
            sb.Append(" --audio-format-change ").Append(profile.GetAudioFormatChangeModeArgument());
            if (profile?.IgnoreVideoDisplayChanges == true)
            {
                sb.Append(" --ignore-video-display-changes");
            }

            bool loadV2 = false;
            if (   streamFormat != VideoStreamFormat.MPEG2
                && streamFormat != VideoStreamFormat.H264)
            {
                sb.Append(" --loadv2");
                loadV2 = true;
            }

            if (mode == ProcMode.FilterAdjust)
            {
                sb.Append(" --mode ts_analyze");
            }
            else if (mode.HasCmAnalysis())
            {
                sb.Append(" --mode cm");
            }
            else if(mode == ProcMode.DrcsCheck)
            {
                sb.Append(" --mode drcs");
            }
            else if (isGeneric)
            {
                sb.Append(" --mode g");
            }

            if(setting.DumpFilter)
            {
                sb.Append(" --dump-filter");
            }

            if(setting.PrintTimePrefix)
            {
                sb.Append(" --print-prefix time");
            }

            sb.Append(" -i \"")
                .Append(src)
                .Append("\" -s ")
                .Append(serviceId)
                .Append(" --drcs \"")
                .Append(GetDRCSMapPath())
                .Append("\"");

            if (!string.IsNullOrEmpty(setting.TsReadExPath))
            {
                sb.Append(" --tsreadex \"")
                    .Append(setting.TsReadExPath)
                    .Append("\"");
            }

            if (srcOrg != null)
            {
                sb.Append(" --original-input-file \"").Append(srcOrg).Append("\"");
            }

            if(inHandle != null)
            {
                sb.Append(" --resource-manager ")
                    .Append(inHandle)
                    .Append(':')
                    .Append(outHandle);
            }

            // スケジューリングが有効な場合はエンコード時にアフィニティを設定するので
            // ここでは設定しない
            if (setting.SchedulingEnabled == false &&
                setting.AffinitySetting != (int)ProcessGroupKind.None)
            {
                var mask = affinityCreator.GetMask(
                    (ProcessGroupKind)setting.AffinitySetting, pid);
                sb.Append(" --affinity ")
                    .Append(mask.Group)
                    .Append(':')
                    .Append(mask.Mask);
            }

            if (mode == ProcMode.DrcsCheck)
            {
                sb.Append(" --subtitles");
            }
            else {
                AppendTsAnalysisArgs(sb, profile, loadV2);
                if (mode == ProcMode.FilterAdjust)
                {
                    sb.Append(" -w \"").Append(workPath).Append("\" --no-remove-tmp");
                    return sb.ToString();
                }

                int outputMask = profile.OutputMask;
                if (outputMask == 0)
                {
                    outputMask = 1;
                }

                sb.Append(" -w \"")
                    .Append(workPath)
                    .Append("\" --chapter-exe \"")
                    .Append(setting.ChapterExePath)
                    .Append("\" --jls \"")
                    .Append(setting.JoinLogoScpPath)
                    .Append("\" --cmoutmask ")
                    .Append(outputMask);


                if (mode.HasCmAnalysis())
                {
                    sb.Append(" --chapter");
                    // CM解析のみでも、プロファイルでチャプター出力が有効ならチャプターファイルを出力する
                    // カット調整では出力しない。出力先はAmatsukazeCLI側で入力ファイル名から組み立てるため-oは渡さない
                    if (mode == ProcMode.CMCheck && !profile.DisableChapter && profile.OutputChapter)
                    {
                        sb.Append(" --output-chapter");
                    }
                }
                else {
                    double bitrateCM = profile.BitrateCM;
                    if (bitrateCM == 0)
                    {
                        bitrateCM = 1;
                    }

                    sb.Append(" -o \"")
                        .Append(dst)
                        .Append("\" -et ")
                        .Append(GetEncoderName(profile.EncoderType))
                        .Append(" -e \"")
                        .Append(GetEncoderPath(profile.EncoderType, setting))
                        .Append("\" -j \"")
                        .Append(json)
                        .Append("\"");

                    if (profile.EncoderType == EncoderType.SVTAV1
                        && profile.ForceSAR
                        && profile.ForceSARWidth > 0 && profile.ForceSARHeight > 0)
                    {
                        sb.Append(" --sar ")
                            .Append(profile.ForceSARWidth)
                            .Append(':')
                            .Append(profile.ForceSARHeight);
                    }

                    if (profile.OutputFormat == FormatType.MP4
                        || (profile.OutputFormat == FormatType.TSREPLACE && profile.EncoderType != EncoderType.x262))
                    {
                        sb.Append(" --mp4box \"")
                            .Append(setting.MP4BoxPath)
                            .Append("\" -t \"")
                            .Append(setting.TimelineEditorPath)
                            .Append("\"");
                    }

                    var encoderOption = profile.Mpeg2Partial
                        ? null
                        : ProfileSettingExtensions.NormalizeCommandLineOption(GetEncoderOption(profile));
                    if (string.IsNullOrEmpty(encoderOption) == false)
                    {
                        sb.Append(" -eo \"")
                            .Append(encoderOption)
                            .Append("\"");
                    }
                    if (profile.MuxerAddEncoderCmd)
                    {
                        sb.Append(" --muxer-add-encoder-cmd");
                    }
                    if (profile.SARInContainerOnly)
                    {
                        sb.Append(" --sar-in-container-only");
                    }

                    if (profile.OutputFormat == FormatType.MP4)
                    {
                        sb.Append(" -fmt mp4 -m \"" + setting.MuxerPath + "\"");
                    }
                    else if (profile.OutputFormat == FormatType.MKV)
                    {
                        sb.Append(" -fmt mkv -m \"" + setting.MKVMergePath + "\"");
                    }
                    else if (profile.OutputFormat == FormatType.M2TS)
                    {
                        sb.Append(" -fmt m2ts -m \"" + setting.TsMuxeRPath + "\"");
                    }
                    else if (profile.OutputFormat == FormatType.TS)
                    {
                        sb.Append(" -fmt ts -m \"" + setting.TsMuxeRPath + "\"");
                    }
                    else if (profile.OutputFormat == FormatType.TSREPLACE)
                    {
                        sb.Append(" -fmt tsreplace -m \"" + setting.TsReplacePath + "\"");
                        if (profile.EncoderType == EncoderType.x262)
                        {
                            sb.Append(" --mkvmerge \"").Append(setting.MKVMergePath).Append("\"");
                        }
                    }
                    if (profile.Mpeg2Partial)
                    {
                        sb.Append(" --mpeg2-partial");
                    }
                    if (profile.OutputFormat == FormatType.MP4 && profile.UseMKVWhenSubExists)
                    {
                        sb.Append(" --use-mkv-when-sub-exists")
                            .Append(" --mkvmerge \"")
                            .Append(setting.MKVMergePath)
                            .Append("\"");
                    }
                    if (profile.OutputFormat == FormatType.TSREPLACE && profile.TsreplaceRemoveTypeD)
                    {
                        sb.Append(" --tsreplace-remove-typed");
                    }
                    if (profile.OutputFormat == FormatType.TSREPLACE && profile.AddTsreplaceStartupPreroll)
                    {
                        sb.Append(" --tsreplace-startup-preroll ").Append(TsreplaceStartupPrerollMs);
                    }
                    if (profile.OutputFormat == FormatType.TSREPLACE && profile.TsreplaceMuxTsTempFile)
                    {
                        sb.Append(" --mux-ts-temp");
                    }

                    if (bitrateCM != 1)
                    {
                        sb.Append(" -bcm ").Append(bitrateCM);
                    }
                    if (profile.CMQualityOffset != 0)
                    {
                        sb.Append(" --cm-quality-offset ").Append(profile.CMQualityOffset);
                    }
                    if (setting.EnableX265VFRTimeFactor &&
                        (profile.EncoderType == EncoderType.x265 || profile.EncoderType == EncoderType.NVEnc))
                    {
                        sb.Append(" --timefactor ")
                            .Append(setting.X265VFRTimeFactor.ToString("N2"));
                    }
                    if(profile.NumEncodeBufferFrames > 0)
                    {
                        sb.Append(" -eb ").Append(profile.NumEncodeBufferFrames);
                    }
                    if (profile.EncoderParallel > 1 && !profile.TwoPass)
                    {
                        sb.Append(" --enc-parallel ").Append(profile.EncoderParallel);
                    }
                    if (profile.SplitSub)
                    {
                        sb.Append(" --splitsub");
                    }
                    if (profile.MinOutputDuration > 0)
                    {
                        sb.Append(" --min-output-duration ").Append(profile.MinOutputDuration);
                    }
                    sb.Append(profile.GetCmCutOffsetArguments());
                    if (!profile.DisableChapter)
                    {
                        sb.Append(" --chapter");
                    }
                    if (profile.OutputChapter)
                    {
                        sb.Append(" --output-chapter");
                    }
                    if (profile.EnableNicoJK)
                    {
                        sb.Append(" --nicojk");
                        sb.Append(GetNicoJKProgramStartArgument(profile.EnableNicoJK, programStart));
                        if (profile.IgnoreNicoJKError)
                        {
                            sb.Append(" --ignore-nicojk-error");
                        }
                        if (profile.NicoJKLog)
                        {
                            sb.Append(" --nicojklog");
                        }
                        sb.Append(" --nicojkmask ")
                            .Append(profile.NicoJKFormatMask);
                        sb.Append(GetNicoJKToolArguments(!Util.IsServerLinux(),
                            setting.NicoConvASSPath, setting.NicoJKAssPath, nicoJKAlt, programTitle));
                    }

                    if(profile.FilterOption == FilterOption.Setting)
                    {
                        sb.Append(" -f \"")
                            .Append(CachedAvsScript.GetAvsFilePath(
                                profile.FilterSetting, setting, profile.EncoderType == EncoderType.SVTAV1, GetAvsCacheDirectoryPath()))
                            .Append("\"");
                    }
                    else if(profile.FilterOption == FilterOption.Custom)
                    {
                        if (string.IsNullOrEmpty(profile.FilterPath) == false)
                        {
                            sb.Append(" -f \"")
                                .Append(Path.Combine(GetAvsDirectoryPath(), profile.FilterPath))
                                .Append("\"");
                        }

                        if (string.IsNullOrEmpty(profile.PostFilterPath) == false)
                        {
                            sb.Append(" -pf \"")
                                .Append(Path.Combine(GetAvsDirectoryPath(), profile.PostFilterPath))
                                .Append("\"");
                        }
                    }
                    else if (ProfileSettingExtensions.GetFilterEncoderType(profile.FilterOption) is EncoderType filterEncoderType)
                    {
                        sb.Append(" -eft ")
                            .Append(GetEncoderName(filterEncoderType))
                            .Append(" -ef \"")
                            .Append(GetEncoderPath(filterEncoderType, setting))
                            .Append("\" -efo \"")
                            .Append(ProfileSettingExtensions.GetFilterEncoderOption(profile))
                            .Append("\"");
                        if (profile.EncoderFilterSetting?.EnableDeinterlace == true)
                        {
                            sb.Append(" -efd");
                        }
                    }

                    if (profile.AutoBuffer)
                    {
                        sb.Append(" --bitrate ")
                            .Append(profile.Bitrate.A)
                            .Append(":")
                            .Append(profile.Bitrate.B)
                            .Append(":")
                            .Append(profile.Bitrate.H264);
                    }

                    if (profile.TwoPass)
                    {
                        sb.Append(" --2pass");
                    }

                    if(string.IsNullOrEmpty(profile.AdditionalEraseLogo) == false)
                    {
                        foreach (var logo in profile.AdditionalEraseLogo.Split(
                            new string[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            sb.Append(" --erase-logo \"")
                                .Append(logo)
                                .Append("\"");
                        }
                    }

                    if (profile.EnableAudioEncode)
                    {
                        sb.Append(" -aet ")
                            .Append(GetAudioEncoderName(profile.AudioEncoderType))
                            .Append(" -ae \"")
                            .Append(GetAudioEncoderPath(profile.AudioEncoderType, setting))
                            .Append("\"");

                        var audioEncoderOption = ProfileSettingExtensions.NormalizeCommandLineOption(GetAudioEncoderOption(profile));
                        if (string.IsNullOrEmpty(audioEncoderOption) == false)
                        {
                            sb.Append(" -aeo \"")
                                .Append(audioEncoderOption)
                                .Append("\"");
                        }
                        if (profile.EnableAudioBitrate)
                        {
                            sb.Append(" -ab ").Append(profile.AudioBitrateInKbps);
                        }

                    }
                } // if (!mode.HasCmAnalysis())

                if (!profile.DisableSubs)
                {
                    sb.Append(" --subtitles");
                    sb.Append(profile.GetPgsSubtitleArguments());
                    // 字幕モード
                    string subModeStr = "arib";
                    if (profile.SubMode != SubtitleMode.Arib)
                    {
                        switch (profile.SubMode)
                        {
                            case SubtitleMode.WhisperFallback: subModeStr = "whisper-fallback"; break;
                            case SubtitleMode.WhisperAlways: subModeStr = "whisper-always"; break;
                            case SubtitleMode.Arib:
                            default: subModeStr = "arib"; break;
                        }
                        sb.Append(" --sub-mode ").Append(subModeStr);
                    }

                    if (string.IsNullOrEmpty(setting.WhisperPath) == false)
                    {
                        sb.Append(" --whisper \"")
                            .Append(setting.WhisperPath)
                            .Append("\"");
                    }
                    if (profile.WhisperModel != WhisperModelType.Unspecified)
                    {
                        string whisperModelStr = null;
                        var whisperModel = profile.WhisperModel;
                        if (whisperModel == WhisperModelType.Auto)
                        {
                            whisperModel = WhisperModelType.AutoCurrent;
                        }
                        switch (whisperModel)
                        {
                            case WhisperModelType.Small: whisperModelStr = "small"; break;
                            case WhisperModelType.Medium: whisperModelStr = "medium"; break;
                            case WhisperModelType.LargeV1: whisperModelStr = "large-v1"; break;
                            case WhisperModelType.LargeV2: whisperModelStr = "large-v2"; break;
                            case WhisperModelType.LargeV3: whisperModelStr = "large-v3"; break;
                            case WhisperModelType.LargeV3Turbo: whisperModelStr = "large-v3-turbo"; break;
                        }
                        if (string.IsNullOrEmpty(whisperModelStr) == false)
                        {
                            sb.Append(" --whisper-model \"")
                                .Append(whisperModelStr)
                                .Append("\"");
                        }
                    }
                    if (string.IsNullOrEmpty(profile.WhisperOption) == false)
                    {
                        sb.Append(" --whisper-option \"")
                            .Append(profile.WhisperOption)
                            .Append("\"");
                    }
                    if (profile.WhisperParallel)
                    {
                        sb.Append(" --whisper-parallel");
                    }
                    if (profile.EnableWebVTT)
                    {
                        sb.Append(" --webvtt");
                        sb.Append(" --b24tovtt \"")
                            .Append(setting.B24ToVttPath)
                            .Append("\" --psisiarc \"")
                            .Append(setting.PsisiarcPath)
                            .Append("\"");
                    }
                }

                if (string.IsNullOrEmpty(jlscommand) == false)
                {
                    sb.Append(" --jls-cmd \"")
                        .Append(Path.Combine(GetJLDirectoryPath(), jlscommand))
                        .Append("\"");
                }
                if (string.IsNullOrEmpty(jlsopt) == false)
                {
                    sb.Append(" --jls-option \"")
                        .Append(jlsopt)
                        .Append("\"");
                }
                if (string.IsNullOrEmpty(ceopt) == false)
                {
                    sb.Append(" --chapter-exe-options \"")
                        .Append(ceopt)
                        .Append("\"");
                }

                if (ignoreNoLogo)
                {
                    sb.Append(" --ignore-no-logo");
                }
                if (profile.LooseLogoDetection)
                {
                    sb.Append(" --loose-logo-detection");
                }
                if (profile.IgnoreNoDrcsMap)
                {
                    sb.Append(" --ignore-no-drcsmap");
                }
                if (profile.NoLogoInCM)
                {
                    sb.Append(" --no-logo-in-cm");
                }
                if (profile.NoDelogo)
                {
                    sb.Append(" --no-delogo");
                }
                sb.Append(" --auto-logo-detect ")
                    .Append(setting.AutoLogoPendingDisabled ? 0 : 1);
                if (profile.ParallelLogoAnalysis)
                {
                    sb.Append(" --parallel-logo-analysis ");
                    if (setting.NumParallelLogoAnalysis <= 0)
                    {
                        sb.Append("auto");
                    }
                    else
                    {
                        sb.Append(setting.NumParallelLogoAnalysis);
                    }
                }
                if (profile.NoRemoveTmp || mode == ProcMode.TrimAdjust)
                {
                    sb.Append(" --no-remove-tmp");
                }
                if (setting.CopyTrimAVS)
                {
                    sb.Append(" --copy-trimavs");
                }
                if (setting.OutputChapterExe)
                {
                    sb.Append(" --output-chapter-exe");
                }
                if (profile.EnableMaxFadeLength)
                {
                    sb.Append(" --max-fade-length ").Append(profile.MaxFadeLength);
                }
                if (string.IsNullOrEmpty(trimavs) == false)
                {
                    sb.Append(" --trimavs \"").Append(trimavs).Append("\"");
                }
                if (string.IsNullOrEmpty(divfile) == false)
                {
                    sb.Append(" --divfile \"").Append(divfile).Append("\"");
                }
                if (string.IsNullOrEmpty(resumeDir) == false)
                {
                    sb.Append(" --resume-dir \"").Append(resumeDir).Append("\"");
                }
                if (profile.EnableAnalysisReuse && string.IsNullOrEmpty(analysisCachePath) == false)
                {
                    sb.Append(" --analysis-cache \"").Append(analysisCachePath).Append("\"");
                }
                if (AppData_.setting.ExclusiveBatExec)
                {
                    sb.Append(" --exclusive-bat-exec");
                }
                if (string.IsNullOrEmpty(profile.PreEncodeBatchFile) == false)
                {
                    sb.Append(" --pre-enc-bat \"").Append(Path.Combine(batDir, profile.PreEncodeBatchFile)).Append("\"");
                }

                if (logofiles != null)
                {
                    foreach (var logo in logofiles)
                    {
                        sb.Append(" --logo \"").Append(GetLogoFilePath(logo)).Append("\"");
                    }
                }
                if (profile.SystemAviSynthPlugin)
                {
                    sb.Append(" --systemavsplugin");
                }
            }

            return sb.ToString();
        }

        public Task ClientQueueUpdate(QueueUpdate update)
        {
            return Client.OnUIData(new UIData()
            {
                QueueUpdate = update
            });
        }

        private void CleanTmpDir()
        {
            var pathComparer = Util.IsServerWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var resumeDirs = new HashSet<string>(pathComparer);
            foreach (var item in queueManager.GetQueueSnapshot())
            {
                if (string.IsNullOrWhiteSpace(item.ResumeDir))
                {
                    continue;
                }
                try
                {
                    resumeDirs.Add(NormalizeDirectoryPath(item.ResumeDir));
                }
                catch (Exception ex)
                {
                    Util.AddLog("[Queue] 再利用用一時フォルダを正規化できないため除外できません: " + item.ResumeDir, ex);
                }
            }

            // amtディレクトリ
            foreach (var dir in Directory
                .GetDirectories(AppData_.setting.ActualWorkPath, "amt*"))
            {
                try
                {
                    if (resumeDirs.Contains(NormalizeDirectoryPath(dir)))
                    {
                        Util.AddLog("[Queue] キューで再利用予定の一時フォルダを削除対象から除外しました: " + dir, null);
                        continue;
                    }
                    Directory.Delete(dir, true);
                }
                catch (Exception) { } // 例外は無視
            }
            // amtファイル
            foreach (var file in Directory
                .GetFiles(AppData_.setting.ActualWorkPath, "amt*"))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception) { } // 例外は無視
            }
            // slimtsファイル
            foreach (var file in Directory
                .GetFiles(AppData_.setting.ActualWorkPath, "slimts*.ts"))
            {
                try
                {
                    // 拡張子なしファイルがある場合は使用中なので除く
                    var meta = Path.Combine(AppData_.setting.ActualWorkPath, Path.GetFileNameWithoutExtension(file));
                    if(!File.Exists(meta))
                    {
                        File.Delete(file);
                    }
                }
                catch (Exception) { } // 例外は無視
            }
        }

        private static string NormalizeDirectoryPath(string path)
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        internal static bool ConfiguredPathExists(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            if (File.Exists(path))
                return true;
            if (!Util.IsServerLinux() || Path.IsPathRooted(path))
                return false;

            // Linuxの自動検出で保存された実行ファイル名も確認する。
            var pathEnv = Environment.GetEnvironmentVariable("PATH");
            return !string.IsNullOrEmpty(pathEnv) && pathEnv.Split(':')
                .Any(directory => File.Exists(Path.Combine(directory, path)));
        }

        private static void CheckPath(string name, string path)
        {
            if (!string.IsNullOrEmpty(path) && !ConfiguredPathExists(path))
                throw new InvalidOperationException(name + "パスが無効です: " + path);
        }

        private static void CheckDoubleDeinterlace(ProfileSetting profile)
        {
            if (profile.EncoderType != EncoderType.QSVEnc
                && profile.EncoderType != EncoderType.NVEnc
                && profile.EncoderType != EncoderType.VCEEnc)
            {
                return;
            }

            bool filterDeinterlace = profile.FilterOption == FilterOption.Setting
                && profile.FilterSetting?.EnableDeinterlace == true;
            if (ProfileSettingExtensions.GetFilterEncoderType(profile.FilterOption).HasValue)
            {
                filterDeinterlace = profile.EncoderFilterSetting?.EnableDeinterlace == true
                    || ProfileSettingExtensions.HasDeinterlaceOption(
                        ProfileSettingExtensions.GetFilterEncoderOption(profile));
            }
            if (filterDeinterlace
                && ProfileSettingExtensions.HasDeinterlaceOption(
                    ProfileSettingExtensions.GetEncoderOption(profile)))
            {
                throw new ArgumentException("フィルタとエンコーダ追加オプションの両方でインターレース解除が指定されています。どちらか一方の指定を解除してください。");
            }
        }

        private static void CheckSetting(ProfileSetting profile, Setting setting)
        {
            CheckPath("AmatsukazeCLI", setting.AmatsukazePath);

            if(setting.WorkPath.EndsWith(Path.DirectorySeparatorChar.ToString()))
            {
                setting.WorkPath = setting.WorkPath.TrimEnd(Path.DirectorySeparatorChar);
            }
            string workPath = setting.ActualWorkPath;
            if (!Directory.Exists(workPath))
            {
                throw new InvalidOperationException(
                    "一時フォルダパスが無効です: " + workPath + ServerSupport.GetServiceContextPathHint(workPath));
            }

            // パスが設定されていたらファイル存在チェック
            CheckPath("x264", setting.X264Path);
            CheckPath("x265", setting.X265Path);
            CheckPath("QSVEnc", setting.QSVEncPath);
            CheckPath("NVEnc", setting.NVEncPath);
            CheckPath("VCEEnc", setting.VCEEncPath);
            CheckPath("SVTAV1", setting.SVTAV1Path);
            CheckPath("x262", setting.X262Path);

            CheckPath("L-SMASH Muxer", setting.MuxerPath);
            CheckPath("MP4Box", setting.MP4BoxPath);
            CheckPath("TimelineEditor", setting.TimelineEditorPath);
            CheckPath("MKVMerge", setting.MKVMergePath);
            CheckPath("ChapterExe", setting.ChapterExePath);
            CheckPath("JoinLogoScp", setting.JoinLogoScpPath);
            CheckPath("NicoConvAss", setting.NicoConvASSPath);
            CheckPath("nicojk_ass", setting.NicoJKAssPath);
            CheckPath("tsMuxeR", setting.TsMuxeRPath);
            CheckPath("SCRename.vbs", setting.SCRenamePath);
            CheckPath("AutoVfr.exe", setting.AutoVfrPath);

            CheckPath("neroAacEnc", setting.NeroAacEncPath);
            CheckPath("qaac", setting.QaacPath);
            CheckPath("fdkaac", setting.FdkaacPath);
            CheckPath("opusenc", setting.OpusEncPath);

            CheckPath("b24tovtt", setting.B24ToVttPath);
            CheckPath("tsreadex", setting.TsReadExPath);
            CheckPath("psisiarc", setting.PsisiarcPath);
            CheckPath("whisper", setting.WhisperPath);

            if (profile != null)
            {
                string encoderPath = GetEncoderPath(profile.EncoderType, setting);
                if (string.IsNullOrEmpty(encoderPath))
                {
                    throw new ArgumentException("エンコーダパスが設定されていません");
                }

                if (profile.EncoderType == EncoderType.x262
                    && profile.OutputFormat != FormatType.MKV && profile.OutputFormat != FormatType.TSREPLACE)
                {
                    throw new ArgumentException("x262はMKVまたはTS (replace)出力でのみ使用できます。");
                }

                if (profile.Mpeg2Partial)
                {
                    if (profile.EncoderType != EncoderType.x262 || profile.OutputFormat != FormatType.TSREPLACE)
                    {
                        throw new ArgumentException("カット境界再エンコードにはx262とTS (replace)出力が必要です。");
                    }
                    if (!ProfileSettingExtensions.Mpeg2PartialOutputMasks.Contains(profile.OutputMask)
                        || profile.DisableChapter)
                    {
                        throw new ArgumentException("カット境界再エンコードにはCM解析を伴うカット出力が必要です。");
                    }
                    if (profile.FilterOption != FilterOption.None || profile.EnableAudioEncode
                        || !profile.NoDelogo || !string.IsNullOrEmpty(profile.AdditionalEraseLogo)
                        || profile.TwoPass)
                    {
                        throw new ArgumentException("カット境界再エンコードではフィルタ、音声エンコード、ロゴ消し、2パスエンコードを使用できません。");
                    }
                    if (profile.EncoderParallel != 1)
                    {
                        throw new ArgumentException("カット境界再エンコードではエンコード分割並列を使用できません。");
                    }
                    if (!string.IsNullOrEmpty(profile.PreEncodeBatchFile) || profile.UseMKVWhenSubExists)
                    {
                        throw new ArgumentException("カット境界再エンコードではエンコード前バッチと字幕存在時のMKV切替を使用できません。");
                    }
                }

                var filterEncoderType = ProfileSettingExtensions.GetFilterEncoderType(profile.FilterOption);
                if (filterEncoderType.HasValue)
                {
                    string filterEncoderPath = GetEncoderPath(filterEncoderType.Value, setting);
                    if (string.IsNullOrEmpty(filterEncoderPath))
                    {
                        throw new ArgumentException(filterEncoderType.Value + "フィルタのエンコーダパスが設定されていません");
                    }
                    if (string.IsNullOrWhiteSpace(ProfileSettingExtensions.GetFilterEncoderOption(profile)))
                    {
                        Util.AddLog("警告: エンコーダフィルタのオプションが空です（フィルタなしと同じ動作になります）", null);
                    }
                    // 本エンコーダが分割並列を自前で行うエンコーダ(QSVEnc/NVEnc/VCEEnc)の場合、
                    // 別プロセスのフィルタがフレーム数を変更するとチャンクの開始フレーム位置がずれるため併用できない
                    if (filterEncoderType.Value != profile.EncoderType
                        && profile.EncoderParallel > 1 && !profile.TwoPass
                        && (profile.EncoderType == EncoderType.QSVEnc
                            || profile.EncoderType == EncoderType.NVEnc
                            || profile.EncoderType == EncoderType.VCEEnc))
                    {
                        throw new ArgumentException(profile.EncoderType +
                            "では、本エンコーダと異なるエンコーダフィルタとエンコード分割並列を併用できません");
                    }
                }

                if (profile.OutputFormat == FormatType.MP4)
                {
                    if (string.IsNullOrEmpty(setting.MuxerPath))
                    {
                        throw new ArgumentException("L-SMASH Muxerパスが設定されていません");
                    }
                    if (string.IsNullOrEmpty(setting.MP4BoxPath))
                    {
                        throw new ArgumentException("MP4Boxパスが指定されていません");
                    }
                    if (string.IsNullOrEmpty(setting.TimelineEditorPath))
                    {
                        throw new ArgumentException("Timelineeditorパスが設定されていません");
                    }
                }
                else if(profile.OutputFormat == FormatType.MKV)
                {
                    if (string.IsNullOrEmpty(setting.MKVMergePath))
                    {
                        throw new ArgumentException("MKVMergeパスが設定されていません");
                    }
                }
                else if (profile.OutputFormat == FormatType.TSREPLACE)
                {
                    if (string.IsNullOrEmpty(setting.TsReplacePath))
                    {
                        throw new ArgumentException("tsreplaceパスが設定されていません");
                    }
                    if (profile.EncoderType == EncoderType.SVTAV1)
                    {
                        throw new ArgumentException("TS (replace)使用時は、SVT-AV1は使用できません。");
                    }
                    if (profile.EncoderType == EncoderType.x262 && string.IsNullOrEmpty(setting.MKVMergePath))
                    {
                        throw new ArgumentException("x262のTS (replace)出力にはMKVMergeパスが設定されていません。");
                    }
                }
                else if (profile.OutputFormat == FormatType.TS || profile.OutputFormat == FormatType.M2TS)
                {
                    if (string.IsNullOrEmpty(setting.TsMuxeRPath))
                    {
                        throw new ArgumentException("tsMuxeRパスが設定されていません");
                    }
                }

                if (!profile.DisableChapter)
                {
                    if (string.IsNullOrEmpty(setting.ChapterExePath))
                    {
                        throw new ArgumentException("ChapterExeパスが設定されていません");
                    }
                    if (string.IsNullOrEmpty(setting.JoinLogoScpPath))
                    {
                        throw new ArgumentException("JoinLogoScpパスが設定されていません");
                    }
                }

                if (profile.EnableNicoJK)
                {
                    if (Util.IsServerLinux() && string.IsNullOrEmpty(setting.NicoJKAssPath))
                    {
                        throw new ArgumentException("nicojk_assパスが設定されていません");
                    }
                    if (!Util.IsServerLinux()
                        && string.IsNullOrEmpty(setting.NicoConvASSPath)
                        && string.IsNullOrEmpty(setting.NicoJKAssPath))
                    {
                        throw new ArgumentException("NicoConvASSまたはnicojk_assのパスが設定されていません");
                    }
                    // exeは直接起動するので、Pythonが要るのは.pyを指定したときだけ
                    if (!string.IsNullOrEmpty(setting.NicoJKAssPath)
                        && setting.NicoJKAssPath.EndsWith(".py", StringComparison.OrdinalIgnoreCase)
                        && (Util.IsServerLinux() || string.IsNullOrEmpty(setting.NicoConvASSPath)))
                    {
                        PythonExecutableResolver.ResolveOrThrow("nicojk_ass.py");
                    }
                }

                if (profile.EnableRename)
                {
                    if (string.IsNullOrEmpty(setting.SCRenamePath))
                    {
                        throw new ArgumentException("SCRenameパスが設定されていません");
                    }
                    var fileName = Path.GetFileName(setting.SCRenamePath);
                    if (string.Equals(Path.GetExtension(fileName), ".py", StringComparison.OrdinalIgnoreCase))
                    {
                        PythonExecutableResolver.ResolveOrThrow("SCRename.py");
                    }
                    // 間違える人がいるかも知れないので一応チェックしておく
                    if(fileName.Equals("SCRename.bat", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("SCRenameEDCB.bat", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException("SCRenameはbatファイルではなくvbs/pyファイルへのパスを設定してください");
                    }
                    if (string.IsNullOrEmpty(profile.RenameFormat))
                    {
                        throw new ArgumentException("リネームフォーマットが設定されていません");
                    }
                }

                if(profile.FilterOption == FilterOption.Setting &&
                    profile.FilterSetting.EnableDeinterlace &&
                    profile.FilterSetting.DeinterlaceAlgorithm == DeinterlaceAlgorithm.AutoVfr)
                {
                    if(string.IsNullOrEmpty(setting.AutoVfrPath))
                    {
                        throw new ArgumentException("AutoVfr.exeパスが設定されていません");
                    }
                }

                if (profile.EnableAudioEncode)
                {
                    string audioEncoderPath = GetAudioEncoderPath(profile.AudioEncoderType, setting);
                    if (string.IsNullOrEmpty(audioEncoderPath))
                    {
                        throw new ArgumentException("音声エンコーダパスが設定されていません");
                    }
                }

                if (!profile.DisableSubs)
                {
                    if (profile.EnableWebVTT)
                    {
                        if (string.IsNullOrEmpty(setting.B24ToVttPath))
                        {
                            throw new ArgumentException("b24tovttパスが設定されていません");
                        }
                        if (string.IsNullOrEmpty(setting.TsReadExPath))
                        {
                            throw new ArgumentException("tsreadexパスが設定されていません");
                        }
                        if (string.IsNullOrEmpty(setting.PsisiarcPath))
                        {
                            throw new ArgumentException("psisiarcパスが設定されていません");
                        }
                    }
                    if (profile.SubMode != SubtitleMode.Arib)
                    {
                        if (string.IsNullOrEmpty(setting.WhisperPath))
                        {
                            throw new ArgumentException("Whisperパスが設定されていません");
                        }
                    }
                }
            }
        }

        private void CheckAutoSelect(AutoSelectProfile profile)
        {
            foreach(var cond in profile.Conditions)
            {
                if(cond.Profile != null)
                {
                    if(!profiles.ContainsKey(cond.Profile))
                    {
                        throw new ArgumentException("プロファイル「" + cond.Profile + "」がありません");
                    }
                }
            }
        }

        private async Task QueueThread()
        {
            try
            {
                await firstFileScan.Task;
                while (await queueQ.OutputAvailableAsync())
                {
                    string requestId = null;
                    var req = await queueQ.ReceiveAsync();
                    if (req.GetType() == typeof(AddQueueRequest))
                    {
                        AddQueueRequest reqAddQueue = req as AddQueueRequest;
                        await queueManager.AddQueue(reqAddQueue);
                        requestId = reqAddQueue.RequestId;
                    }
                    else if (req.GetType() == typeof(ChangeItemData))
                    {
                        ChangeItemData reqChangeItem = req as ChangeItemData;
                        await ChangeItem(reqChangeItem);
                        requestId = reqChangeItem.RequestId;
                    }
                    await Client.OnAddResult(requestId);
                }
            }
            catch (Exception exception)
            {
                await FatalError("QueueThreadがエラー終了しました", exception);
            }
        }

        internal class ProfileTuple
        {
            public ProfileSetting Profile;
            public int Priority;
        }

        internal ProfileTuple GetProfile(List<string> tags, string fileName, int width, int height,
            List<GenreItem> genre, int serviceId, string profileName)
        {
            bool isAuto = false;
            int resolvedPriority = 0;
            profileName = ServerSupport.ParseProfileName(profileName, out isAuto);
            if (isAuto)
            {
                if (autoSelects.ContainsKey(profileName) == false)
                {
                    return null;
                }
                if(serviceId == -1)
                {
                    // TS情報がない
                    return null;
                }
                var resolvedProfile = ServerSupport.AutoSelectProfile(tags, fileName, width, height,
                    genre, serviceId, autoSelects[profileName], out resolvedPriority);
                if (resolvedProfile == null)
                {
                    return null;
                }
                profileName = resolvedProfile;
            }
            if (profiles.ContainsKey(profileName) == false)
            {
                return null;
            }
            return new ProfileTuple()
            {
                Profile = profiles[profileName],
                Priority = resolvedPriority
            };
        }

        internal ProfileTuple GetProfile(QueueItem item, string profileName)
        {
            return GetProfile(item.Tags, Path.GetFileName(item.SrcPath), item.ImageWidth, item.ImageHeight,
                item.Genre, item.ServiceId, profileName);
        }

        private bool ReadLogoFile(LogoSetting setting, string filepath)
        {
            try
            {
                var logo = new LogoFile(amtcontext, filepath);

                setting.FileName = Path.GetFileName(filepath);
                setting.LogoName = logo.Name;
                setting.ServiceId = logo.ServiceId;

                return true;
            }
            catch(IOException)
            {
                return false;
            }
        }

        private async Task WatchFileThread()
        {
            try
            {
                var completion = watchFileQ.OutputAvailableAsync();

                var logoDirTime = DateTime.MinValue;
                var logoTime = new Dictionary<string,DateTime>();

                var jlsDirTime = DateTime.MinValue;
                var avsDirTime = DateTime.MinValue;
                var batDirTime = DateTime.MinValue;
                var profileDirTime = DateTime.MinValue;

                // 初期化
                foreach (var service in AppData_.services.ServiceMap.Values)
                {
                    foreach (var logo in service.LogoSettings)
                    {
                        // 全てのロゴは存在しないところからスタート
                        logo.Exists = (logo.FileName == LogoSetting.NO_LOGO);
                    }
                }

                while (true)
                {
                    string logopath = GetLogoDirectoryPath();
                    if (Directory.Exists(logopath))
                    {
                        var map = AppData_.services.ServiceMap;

                        var logoDict = new Dictionary<string, LogoSetting>();
                        foreach (var service in map.Values)
                        {
                            foreach (var logo in service.LogoSettings)
                            {
                                if(logo.FileName != LogoSetting.NO_LOGO)
                                {
                                    logoDict.Add(logo.FileName, logo);
                                }
                            }
                        }

                        var updatedServices = new List<int>();

                        var lastModified = Directory.GetLastWriteTime(logopath);
                        if (logoDirTime != lastModified || serviceListUpdated)
                        {
                            logoDirTime = lastModified;

                            // ファイルの個数が変わった or サービスリストが変わった

                            if (serviceListUpdated)
                            {
                                // サービスリストが変わってたら再度追加処理
                                logoTime.Clear();
                            }

                            var newTime = new Dictionary<string, DateTime>();
                            foreach (var filepath in Directory.GetFiles(logopath)
                                .Where(s => s.EndsWith(".lgd", StringComparison.OrdinalIgnoreCase)))
                            {
                                newTime.Add(filepath, File.GetLastWriteTime(filepath));
                            }

                            foreach (var path in logoTime.Keys.Union(newTime.Keys))
                            {
                                var name = Path.GetFileName(path);
                                if (!newTime.ContainsKey(path))
                                {
                                    // 消えた
                                    if (logoDict.ContainsKey(name))
                                    {
                                        logoDict[name].Exists = false;
                                        updatedServices.Add(logoDict[name].ServiceId);
                                    }
                                }
                                else if (!logoTime.ContainsKey(path))
                                {
                                    // 追加された
                                    if (logoDict.ContainsKey(name))
                                    {
                                        if (logoDict[name].Exists == false)
                                        {
                                            logoDict[name].Exists = true;
                                            ReadLogoFile(logoDict[name], path);
                                            updatedServices.Add(logoDict[name].ServiceId);
                                        }
                                    }
                                    else
                                    {
                                        var setting = new LogoSetting();
                                        ReadLogoFile(setting, path);

                                        if (map.ContainsKey(setting.ServiceId))
                                        {
                                            setting.Exists = true;
                                            setting.Enabled = true;
                                            setting.From = new DateTime(2000, 1, 1);
                                            setting.To = new DateTime(2030, 12, 31);

                                            map[setting.ServiceId].LogoSettings.Add(setting);
                                            updatedServices.Add(setting.ServiceId);
                                        }
                                    }
                                }
                                else if (logoTime[path] != newTime[path])
                                {
                                    // 変更されたファイル
                                    if (logoDict.ContainsKey(name))
                                    {
                                        ReadLogoFile(logoDict[name], path);
                                        updatedServices.Add(logoDict[name].ServiceId);
                                    }
                                }
                            }

                            logoTime = newTime;
                        }
                        else
                        {
                            // ファイルは同じなので、個々のファイルの更新を見る
                            foreach (var key in logoTime.Keys)
                            {
                                var lastMod = File.GetLastWriteTime(key);
                                if (logoTime[key] != lastMod)
                                {
                                    logoTime[key] = lastMod;

                                    var name = Path.GetFileName(key);
                                    if (logoDict.ContainsKey(name))
                                    {
                                        ReadLogoFile(logoDict[name], key);
                                        updatedServices.Add(logoDict[name].ServiceId);
                                    }
                                }
                            }
                        }

                        if (serviceListUpdated)
                        {
                            // サービスリストが変わってたら設定保存
                            serviceListUpdated = false;
                            settingUpdated = true;
                        }

                        if (updatedServices.Count > 0)
                        {
                            // 更新をクライアントに通知
                            foreach (var updatedServiceId in updatedServices.Distinct())
                            {
                                await Client.OnServiceSetting(new ServiceSettingUpdate() {
                                    Type = ServiceSettingUpdateType.Update,
                                    ServiceId = updatedServiceId,
                                    Data = map[updatedServiceId]
                                });
                            }
                            // キューを再始動
                            var waits = new List<Task>();
                            UpdateQueueItems(waits);
                            await Task.WhenAll(waits);
                        }
                    }

                    string jlspath = GetJLDirectoryPath();
                    if (Directory.Exists(jlspath))
                    {
                        var lastModified = Directory.GetLastWriteTime(jlspath);
                        if (jlsDirTime != lastModified)
                        {
                            jlsDirTime = lastModified;

                            JlsCommandFiles = Directory.GetFiles(jlspath)
                                .Select(s => Path.GetFileName(s)).ToList();
                            await Client.OnCommonData(new CommonData()
                            {
                                JlsCommandFiles = JlsCommandFiles
                            });
                        }
                    }

                    string avspath = GetAvsDirectoryPath();
                    if (Directory.Exists(avspath))
                    {
                        var lastModified = Directory.GetLastWriteTime(avspath);
                        if (avsDirTime != lastModified)
                        {
                            avsDirTime = lastModified;

                            var files = Directory.GetFiles(avspath)
                                .Where(f => f.EndsWith(".avs", StringComparison.OrdinalIgnoreCase))
                                .Select(f => Path.GetFileName(f));

                            MainScriptFiles = files
                                .Where(f => f.StartsWith("メイン_")).ToList();

                            PostScriptFiles = files
                                .Where(f => f.StartsWith("ポスト_")).ToList();

                            await Client.OnCommonData(new CommonData()
                            {
                                MainScriptFiles = MainScriptFiles,
                                PostScriptFiles = PostScriptFiles
                            });
                        }
                    }

                    string batpath = GetBatDirectoryPath();
                    if (Directory.Exists(batpath))
                    {
                        var lastModified = Directory.GetLastWriteTime(batpath);
                        if (batDirTime != lastModified)
                        {
                            batDirTime = lastModified;

                            var files = Directory.GetFiles(batpath)
                                .Where(f => {
                                    if (Util.IsServerWindows()) {
                                        return f.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
                                               f.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
                                    } else {
                                        return f.EndsWith(".sh", StringComparison.OrdinalIgnoreCase);
                                    }
                                })
                                .Select(f => Path.GetFileName(f));

                            AddQueueBatFiles = files
                                .Where(f => f.StartsWith("追加時_")).ToList();
                            PreBatFiles = files
                                .Where(f => f.StartsWith("実行前_")).ToList();
                            PostBatFiles = files
                                .Where(f => f.StartsWith("実行後_")).ToList();
                            PreEncodeBatFiles = files
                                .Where(f => f.StartsWith("エンコード前_")).ToList();
                            QueueFinishBatFiles = files
                                .Where(f => f.StartsWith("キュー完了後_")).ToList();

                            await Client.OnCommonData(new CommonData()
                            {
                                AddQueueBatFiles = AddQueueBatFiles,
                                PreBatFiles = PreBatFiles,
                                PreEncodeBatFiles = PreEncodeBatFiles,
                                PostBatFiles = PostBatFiles,
                                QueueFinishBatFiles = QueueFinishBatFiles
                            });
                        }
                    }

                    string profilepath = GetProfileDirectoryPath();
                    if(!Directory.Exists(profilepath))
                    {
                        Directory.CreateDirectory(profilepath);
                    }
                    {
                        var lastModified = Directory.GetLastWriteTime(profilepath);
                        if (profileDirTime != lastModified)
                        {
                            profileDirTime = lastModified;

                            var newProfiles = Directory.GetFiles(profilepath)
                                .Where(s => s.EndsWith(".profile", StringComparison.OrdinalIgnoreCase))
                                .Select(s => Path.GetFileNameWithoutExtension(s))
                                .ToArray();

                            var initialUpdate = (profiles.Count == 0);
                            var profilesChanged = false;

                            foreach (var name in newProfiles.Union(profiles.Keys.ToArray(), StringComparer.OrdinalIgnoreCase))
                            {
                                var filepath = GetProfilePath(profilepath, name);
                                if (profiles.ContainsKey(name) == false)
                                {
                                    // 追加された
                                    try
                                    {
                                        var profile = ReadProfile(filepath);
                                        profile.Name = name;
                                        profile.LastUpdate = File.GetLastWriteTime(filepath);
                                        profiles.Add(profile.Name, profile);
                                        profilesChanged = true;
                                        await Client.OnProfile(new ProfileUpdate()
                                        {
                                            Type = UpdateType.Add,
                                            Profile = profile
                                        });
                                    }
                                    catch (Exception e)
                                    {
                                        await FatalError("プロファイル「" + filepath + "」の読み込みに失敗", e);
                                    }
                                }
                                else if (newProfiles.Contains(name, StringComparer.OrdinalIgnoreCase) == false)
                                {
                                    // 削除された
                                    var profile = profiles[name];
                                    profiles.Remove(name);
                                    profilesChanged = true;
                                    await Client.OnProfile(new ProfileUpdate()
                                    {
                                        Type = UpdateType.Remove,
                                        Profile = profile
                                    });
                                }
                                else
                                {
                                    var profile = profiles[name];
                                    var lastUpdate = File.GetLastWriteTime(filepath);
                                    if (profile.LastUpdate != lastUpdate)
                                    {
                                        try
                                        {
                                            // 変更された
                                            profile = ReadProfile(filepath);
                                            profile.Name = name;
                                            profile.LastUpdate = lastUpdate;
                                            profiles[name] = profile;
                                            profilesChanged = true;
                                            await Client.OnProfile(new ProfileUpdate()
                                            {
                                                Type = UpdateType.Update,
                                                Profile = profile
                                            });
                                        }
                                        catch (Exception e)
                                        {
                                            await FatalError("プロファイル「" + filepath + "」の読み込みに失敗", e);
                                        }
                                    }
                                }
                            }
                            if (profiles.ContainsKey(ServerSupport.GetDefaultProfileName()) == false)
                            {
                                // デフォルトがない場合は追加しておく
                                var profile = ServerSupport.NormalizeProfile(null);
                                profile.Name = ServerSupport.GetDefaultProfileName();
                                var filepath = GetProfilePath(profilepath, profile.Name);
                                SaveProfile(filepath, profile);
                                profile.LastUpdate = File.GetLastWriteTime(filepath);
                                profiles.Add(profile.Name, profile);
                                profilesChanged = true;
                                await Client.OnProfile(new ProfileUpdate()
                                {
                                    Type = UpdateType.Add,
                                    Profile = profile
                                });
                            }
                            if(initialUpdate)
                            {
                                // 初回の更新時はプロファイル関連付けを
                                // 更新するため再度設定を送る
                                await RequestSetting();
                            }
                            if (profilesChanged)
                            {
                                var waits = new List<Task>();
                                UpdateQueueItems(waits);
                                await Task.WhenAll(waits);
                            }
                        }
                    }

                    {
                        // 自動選択「デフォルト」がない場合は追加
                        if(autoSelects.ContainsKey("デフォルト") == false)
                        {
                            var def = new AutoSelectProfile()
                            {
                                Name = "デフォルト",
                                Conditions = new List<AutoSelectCondition>()
                            };
                            autoSelects.Add(def.Name, def);
                            await Client.OnAutoSelect(new AutoSelectUpdate()
                            {
                                Type = UpdateType.Add,
                                Profile = def
                            });
                            autoSelectUpdated = true;
                        }
                    }

                    firstFileScan.TrySetResult(true);

                    if (await Task.WhenAny(completion, Task.Delay(2000)) == completion)
                    {
                        // 終了
                        return;
                    }
                }
            }
            catch (Exception exception)
            {
                await FatalError(
                    "WatchFileThreadがエラー終了しました", exception);
            }
            finally
            {
                firstFileScan.TrySetResult(true);
            }
        }

        private async Task SaveSettingThread()
        {
            try
            {
                var completion = saveSettingQ.OutputAvailableAsync();

                while (true)
                {
                    if(settingUpdated)
                    {
                        try
                        {
                            SaveAppData();
                        }
                        catch(Exception e)
                        {
                            await FatalError("設定保存に失敗しました", e);
                        }
                        settingUpdated = false;
                    }

                    if (uiStateUpdated)
                    {
                        try
                        {
                            SaveUIState();
                        }
                        catch (Exception e)
                        {
                            await FatalError("UI情報保存に失敗しました", e);
                        }
                        uiStateUpdated = false;
                    }

                    if (autoSelectUpdated)
                    {
                        try
                        {
                            SaveAutoSelectData();
                        }
                        catch (Exception e)
                        {
                            await FatalError("自動選択設定保存に失敗しました", e);
                        }
                        autoSelectUpdated = false;
                    }

                    try
                    {
                        queueManager.SaveQueueData(false);
                    }
                    catch (Exception e)
                    {
                        await FatalError("キュー状態保存に失敗しました", e);
                    }

                    if (await Task.WhenAny(completion, Task.Delay(5000)) == completion)
                    {
                        // 終了
                        return;
                    }
                }
            }
            catch (Exception exception)
            {
                await FatalError(
                    "SaveSettingThreadがエラー終了しました", exception);
            }
        }

        private async Task DrcsThread()
        {
            try
            {
                var completion = drcsQ.OutputAvailableAsync();

                while (true)
                {
                    await drcsManager.Update();

                    if (await Task.WhenAny(completion, Task.Delay(5000)) == completion)
                    {
                        // 終了
                        return;
                    }
                }
            }
            catch (Exception exception)
            {
                await FatalError(
                    "DrcsThreadがエラー終了しました", exception);
            }
        }

        internal void AddOutPathHistory(string path)
        {
            if (UIState_.LastOutputPath != path)
            {
                UIState_.LastOutputPath = path;
                uiStateUpdated = true;
            }
            if (OutPathHistory.AddHistory(path))
            {
                UIState_.OutputPathHistory = OutPathHistory.ToList();
                uiStateUpdated = true;
            }
        }

        private DiskItem MakeDiskItem(string path)
        {
            ulong available = 0;
            ulong total = 0;
            ulong free = 0;
            StorageUtility.GetDiskFreeSpace(path, out available, out total, out free);
            return new DiskItem() { Capacity = (long)total, Free = (long)available, Path = path };
        }

        private void RefrechDiskSpace()
        {
            diskMap = new SortedDictionary<string, DiskItem>();
            if (string.IsNullOrEmpty(AppData_.setting.AlwaysShowDisk) == false)
            {
                foreach (var path in AppData_.setting.AlwaysShowDisk.Split(';'))
                {
                    if (string.IsNullOrEmpty(path))
                    {
                        continue;
                    }
                    try
                    {
                        var diskPath = Path.GetPathRoot(path);
                        diskMap.Add(diskPath, MakeDiskItem(diskPath));
                    }
                    catch (Exception e)
                    {
                        Util.AddLog("ディスク情報取得失敗: ", e);
                    }
                }
            }
            foreach(var item in queueManager.GetQueueSnapshot().
                Where(s => !string.IsNullOrEmpty(s.DstPath)).
                Select(s => Path.GetPathRoot(s.DstPath)))
            {
                if (diskMap.ContainsKey(item) == false)
                {
                    diskMap.Add(item, MakeDiskItem(item));
                }
            }
            if(string.IsNullOrEmpty(AppData_.setting.WorkPath) == false) {
                var diskPath = Path.GetPathRoot(AppData_.setting.WorkPath);
                if (diskMap.ContainsKey(diskPath) == false)
                {
                    diskMap.Add(diskPath, MakeDiskItem(diskPath));
                }
            }
        }

        private static LogoSetting MakeNoLogoSetting(int serviceId)
        {
            return new LogoSetting() {
                FileName = LogoSetting.NO_LOGO,
                LogoName = "ロゴなし",
                ServiceId = serviceId,
                Exists = true,
                Enabled = false,
                From = new DateTime(2000, 1, 1),
                To = new DateTime(2030, 12, 31)
            };
        }

        private void SetDefaultFormat(ProfileSetting profile)
        {
            if (string.IsNullOrWhiteSpace(profile.RenameFormat))
            {
                profile.RenameFormat = "$SCtitle$\\$SCtitle$ $SCpart$第$SCnumber$話 「$SCsubtitle$」 ($SCservice$) [$SCdate$]";
            }
        }

        public Task SaveFilterPreviewProfile(ProfileSetting edited, string destination, bool saveAs, string target = null)
        {
            if (edited == null || string.IsNullOrWhiteSpace(edited.Name))
                throw new ArgumentException("元のプロファイルが指定されていません");
            var name = saveAs ? destination : target ?? edited.Name;
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
                throw new ArgumentException("プロファイル名が不正です");
            var sourceName = saveAs ? edited.Name : name;
            if (!profiles.TryGetValue(sourceName, out var source))
            {
                if (saveAs || target == null)
                    throw new InvalidOperationException("元のプロファイルが見つかりません");
                throw new InvalidOperationException("上書き先のプロファイル「" + sourceName + "」が見つかりません");
            }
            if (!saveAs) name = source.Name;
            if (saveAs && (profiles.ContainsKey(name) || File.Exists(GetProfilePath(GetProfileDirectoryPath(), name))))
                throw new InvalidOperationException("同じ名前のプロファイルが既に存在します");
            var profile = Amatsukaze.Server.Rest.FilterPreviewProfile.Apply(source, edited, name);
            CheckDoubleDeinterlace(profile);
            var path = GetProfilePath(GetProfileDirectoryPath(), name);
            SaveProfile(path, profile);
            profile.LastUpdate = File.GetLastWriteTime(path);
            profiles[name] = profile;
            var waits = new List<Task>();
            UpdateQueueItems(waits);
            var update = new ProfileUpdate { Type = saveAs ? UpdateType.Add : UpdateType.Update, Profile = profile };
            waits.Add(Client.OnProfile(update));
            waits.Add(NotifyMessage("プロファイル「" + name + "」のフィルタを保存しました", false));
            return Task.WhenAll(waits);
        }

        public Task SetProfile(ProfileUpdate data)
        {
            try
            {
                var waits = new List<Task>();
                var message = "プロファイル「"+ data.Profile.Name + "」が見つかりません";

                // 面倒だからAddもUpdateも同じ
                var profilepath = GetProfileDirectoryPath();
                var filepath = GetProfilePath(profilepath, data.Profile.Name);

                if (data.NewName != null)
                {
                    // リネーム
                    if (profiles.ContainsKey(data.Profile.Name))
                    {
                        var profile = profiles[data.Profile.Name];
                        var newfilepath = GetProfilePath(profilepath, data.NewName);
                        File.Move(filepath, newfilepath);
                        profile.Name = data.NewName;
                        profiles.Remove(data.Profile.Name);
                        profiles.Add(profile.Name, profile);
                        message = "プロファイル「" + data.Profile.Name + "」を「" + profile.Name + "」にリネームしました";
                    }
                    // キューを再始動
                    UpdateQueueItems(waits);
                }
                else if (data.Type == UpdateType.Add || data.Type == UpdateType.Update)
                {
                    SetDefaultFormat(data.Profile);
                    if (data.Type == UpdateType.Update)
                    {
                        CheckSetting(data.Profile, AppData_.setting);
                    }
                    CheckDoubleDeinterlace(data.Profile);
                    SaveProfile(filepath, data.Profile);
                    data.Profile.LastUpdate = File.GetLastWriteTime(filepath);
                    if (profiles.ContainsKey(data.Profile.Name))
                    {
                        profiles[data.Profile.Name] = data.Profile;
                        message = "プロファイル「" + data.Profile.Name + "」を更新しました";
                    }
                    else
                    {
                        profiles.Add(data.Profile.Name, data.Profile);
                        message = "プロファイル「" + data.Profile.Name + "」を追加しました";
                    }
                    // キューを再始動
                    UpdateQueueItems(waits);
                }
                else
                {
                    if(profiles.ContainsKey(data.Profile.Name))
                    {
                        File.Delete(filepath);
                        profiles.Remove(data.Profile.Name);
                        message = "プロファイル「" + data.Profile.Name + "」を削除しました";
                    }
                }
                waits.Add(Client.OnProfile(data));
                waits.Add(NotifyMessage(message, false));
                return Task.WhenAll(waits);
            }
            catch (Exception e)
            {
                return NotifyError(e.Message, false);
            }
        }

        public Task SetAutoSelect(AutoSelectUpdate data)
        {
            try
            {
                var waits = new List<Task>();
                var message = "自動選択「" + data.Profile.Name + "」が見つかりません";

                // 面倒だからAddもUpdateも同じ

                if (data.NewName != null)
                {
                    // リネーム
                    if (autoSelects.ContainsKey(data.Profile.Name))
                    {
                        // 名前を書き換える前に重複を拒否し、元の設定を保持する。
                        if (data.NewName == data.Profile.Name)
                        {
                            return NotifyMessage("自動選択の名前は変更されていません", false);
                        }
                        if (!StringComparer.OrdinalIgnoreCase.Equals(data.Profile.Name, data.NewName) &&
                            autoSelects.ContainsKey(data.NewName))
                        {
                            return NotifyError("自動選択「" + data.NewName + "」は既に存在します", false);
                        }
                        var oldName = data.Profile.Name;
                        var profile = autoSelects[oldName];
                        profile.Name = data.NewName;
                        autoSelects.Remove(oldName);
                        autoSelects.Add(profile.Name, profile);
                        message = "自動選択「" + data.Profile.Name + "」を「" + profile.Name + "」にリネームしました";
                        autoSelectUpdated = true;
                    }
                }
                else if (data.Type == UpdateType.Add || data.Type == UpdateType.Update)
                {
                    if (data.Type == UpdateType.Update)
                    {
                        CheckAutoSelect(data.Profile);
                    }
                    if (autoSelects.ContainsKey(data.Profile.Name))
                    {
                        autoSelects[data.Profile.Name] = data.Profile;
                        message = "自動選択「" + data.Profile.Name + "」を更新しました";
                        autoSelectUpdated = true;
                    }
                    else
                    {
                        autoSelects.Add(data.Profile.Name, data.Profile);
                        message = "自動選択「" + data.Profile.Name + "」を追加しました";
                        autoSelectUpdated = true;
                    }
                    // キューを再始動
                    UpdateQueueItems(waits);
                }
                else
                {
                    if (autoSelects.ContainsKey(data.Profile.Name))
                    {
                        autoSelects.Remove(data.Profile.Name);
                        message = "自動選択「" + data.Profile.Name + "」を削除しました";
                        autoSelectUpdated = true;
                    }
                }
                waits.Add(Client.OnAutoSelect(data));
                waits.Add(NotifyMessage(message, false));
                return Task.WhenAll(waits);
            }
            catch (Exception e)
            {
                return NotifyError(e.Message, false);
            }
        }

        public Task SetCommonData(CommonData data)
        {
            try
            {
                if(data.Setting != null)
                {
                    SetDefaultPath(data.Setting);
                    CheckSetting(null, data.Setting);
                    NormalizeAutoLogoPendingSettings(data.Setting);
                    NormalizeUpdateSettings(data.Setting);
                    AppData_.setting = data.Setting;
                    workerPool.SetNumParallel(data.Setting.NumParallel);
                    SetScheduleParam(AppData_.setting.SchedulingEnabled,
                        AppData_.setting.NumGPU, AppData_.setting.MaxGPUResources);

                    if(AppData_.setting.EnableShutdownAction == false &&
                        AppData_.finishSetting.Action == FinishAction.Shutdown) {
                        // 無効な設定となった
                        AppData_.finishSetting.Action = FinishAction.None;
                    }
                    pauseScheduler.NotifySettingChanged();

                    settingUpdated = true;
                    return Task.WhenAll(
                        Client.OnCommonData(new CommonData() {
                            Setting = AppData_.setting,
                            FinishSetting = AppData_.finishSetting
                        }),
                        RequestFreeSpace(),
                        NotifyMessage("設定を更新しました", false));
                }
                else if(data.MakeScriptData != null)
                {
                    ServerSupport.SetDefaultLaunchUserForScript(data.MakeScriptData);
                    AppData_.scriptData = data.MakeScriptData;
                    settingUpdated = true;
                    return Client.OnCommonData(new CommonData() {
                        MakeScriptData = data.MakeScriptData
                    });
                }
                else if(data.FinishSetting != null)
                {
                    if (data.FinishSetting.Action == FinishAction.ExitApplication && !Util.IsServerWindows())
                    {
                        return NotifyError("プログラム終了はWindowsサーバーでのみ使用できます。", false);
                    }
                    AppData_.finishSetting = data.FinishSetting;
                    settingUpdated = true;
                    return Client.OnCommonData(new CommonData() {
                        FinishSetting = data.FinishSetting
                    });
                }
                return Task.FromResult(0);
            }
            catch(Exception e)
            {
                return NotifyError(e.Message, false);
            }
        }

        public Task SendLogoFile(LogoFileData logoData)
        {
            string dirpath = "logo";
            var message = "ロゴファイルの保存に失敗しました。";
            if (logoData.IsAutoLogoPendingResult &&
                logoData.SourceQueueItemId > 0 &&
                autoLogoPendingResolver != null &&
                autoLogoPendingResolver.ShouldDiscardAutoResult(logoData.SourceQueueItemId))
            {
                return NotifyMessage(
                    "手動採用済みのため自動ロゴ生成結果を破棄しました: QID=" + logoData.SourceQueueItemId,
                    false);
            }
            Directory.CreateDirectory(dirpath);
            string prefix = Path.Combine(dirpath, "SID" + logoData.ServiceId.ToString() + "-");
            try
            {
                bool fileAlreadyExists = false;
                {
                    string path = prefix + logoData.LogoIdx + ".lgd";
                    if (File.Exists(path))
                    {
                        // ファイルが存在する場合は、そのファイルとデータを比較
                        var data = File.ReadAllBytes(path);
                        if (data.SequenceEqual(logoData.Data))
                        {
                            fileAlreadyExists = true; // もうすでに同じデータがある場合はファイルを作成しない
                        }
                    }
                }
                var waits = new List<Task>();
                if (!fileAlreadyExists) {
                    for(int i = 1; i <= 1000; i++)
                    {
                        string path = prefix + i + ".lgd";
                        if (File.Exists(path)) {
                            continue;
                        }
                        try
                        {
                            File.WriteAllBytes(path, logoData.Data);
                            message = "ロゴファイルを保存しました: " + path;
                            break;
                        }
                        catch(IOException) { }
                    }
                    waits.Add(NotifyMessage(message, false));
                }
                if (!logoData.IsAutoLogoPendingResult && logoData.SourceQueueItemId > 0)
                {
                    autoLogoPendingResolver?.NotifyManualLogoAccepted(logoData.SourceQueueItemId);
                }
                return Task.WhenAll(waits);
            }
            catch (Exception e)
            {
                return NotifyError(e.Message, false);
            }
        }

        public Task AddQueue(AddQueueRequest req)
        {
            queueQ.Post(req);
            return Task.FromResult(0);
        }

        public Task ChangeItemTask(ChangeItemData data)
        {
            queueQ.Post(data);
            return Task.FromResult(0);
        }

        internal Task<QueueItem> RequeueTrimItem(
            int sourceItemId,
            string profileName,
            int priority,
            List<string> tags,
            string resumeDir,
            bool removeSourceItem)
        {
            return queueManager.RequeueTrimItem(sourceItemId, profileName, priority, tags, resumeDir, removeSourceItem);
        }

        public async Task PauseEncode(PauseRequest request)
        {
            if (request.IsQueue)
            {
                if (request.Pause == false && workerPool.MaintenancePaused)
                {
                    await NotifyError("更新の適用中のため再開できません", false);
                }
                else
                {
                    workerPool.SetPause(request.Pause, false);
                }
            }
            else
            {
                if(request.Index == -1)
                {
                    foreach(var worker in workerPool.Workers.OfType<TranscodeWorker>())
                    {
                        worker.SetSuspend(request.Pause, false);
                    }
                }
                else
                {
                    var workers = workerPool.Workers.ToArray();
                    if(request.Index < workers.Length)
                    {
                        ((TranscodeWorker)workers[request.Index]).SetSuspend(request.Pause, false);
                    }
                }
            }
            Task task = RequestState();
            await task;
        }

        /// <summary>
        /// 更新の適用中だけキューを停止する
        /// </summary>
        internal Task SetMaintenancePause(bool pause)
        {
            workerPool.SetMaintenancePause(pause);
            return RequestState();
        }

        internal bool MaintenancePaused => workerPool.MaintenancePaused;

        public Task CancelAddQueue()
        {
            queueManager.CancelAddQueue();
            return Task.FromResult(0);
        }

        public Task CancelSleep()
        {
            bool needsUpdate = false;

            if(batchFileRunner != null)
            {
                batchFileRunner.Cancel();
                batchFileRunner = null;
                needsUpdate = true;
            }

            if(finishActionRunner != null)
            {
                finishActionRunner.Canceled = true;
                finishActionRunner = null;
                SleepCancel = new FinishSetting();
                needsUpdate = true;
            }

            if(needsUpdate)
            {
                return Client?.OnUIData(new UIData()
                {
                    SleepCancel = SleepCancel
                });
            }
            return Task.FromResult(0);
        }

        // 指定した名前のプロファイルを取得
        internal ProfileSetting GetProfile(string name)
        {
            return profiles.GetOrDefault(name);
        }

        // プロファイルがペンディングとなっているアイテムに対して
        // プロファイルの決定を試みる
        internal ProfileSetting SelectProfile(QueueItem item, out int itemPriority)
        {
            itemPriority = 0;

            bool isAuto = false;
            var profileName = ServerSupport.ParseProfileName(item.ProfileName, out isAuto);

            if (isAuto)
            {
                if (autoSelects.ContainsKey(profileName) == false)
                {
                    item.FailReason = "自動選択「" + profileName + "」がありません";
                    item.State = QueueState.LogoPending;
                    return null;
                }

                var resolvedProfile = ServerSupport.AutoSelectProfile(item, autoSelects[profileName], out itemPriority);
                if (resolvedProfile == null)
                {
                    item.FailReason = "自動選択「" + profileName + "」でプロファイルが選択されませんでした";
                    item.State = QueueState.LogoPending;
                    return null;
                }

                profileName = resolvedProfile;
            }

            if (profiles.ContainsKey(profileName) == false)
            {
                item.FailReason = "プロファイル「" + profileName + "」がありません";
                item.State = QueueState.LogoPending;
                return null;
            }

            return profiles[profileName];
        }

        // 実行できる状態になったアイテムをスケジューラに登録
        internal void ScheduleQueueItem(QueueItem item)
        {
            scheduledQueue.AddQueue(item);

            // OnStartでやると、エンコードが始まってから設定が
            // 変更されたときに反映されないので、ここでやる
            if (AppData_.setting.SupressSleep)
            {
                // サスペンドを抑止
                if (preventSuspend == null)
                {
                    preventSuspend = SystemUtility.CreatePreventSuspendContext();
                }
            }
        }

        // 指定アイテムをキャンセルする
        internal bool CancelItem(QueueItem item)
        {
            foreach (var worker in workerPool.Workers.Cast<TranscodeWorker>())
            {
                if (worker != null)
                {
                    if(worker.CancelItem(item))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        internal void ReScheduleQueue()
        {
            scheduledQueue.MakeDirty();
        }

        internal void ForceStartItem(QueueItem item)
        {
            workerPool.ForceStart(item);
        }

        // 新しいサービスを登録
        internal Task AddService(ServiceSettingElement newElement)
        {
            AppData_.services.ServiceMap.Add(newElement.ServiceId, newElement);
            serviceListUpdated = true;
            return Client.OnServiceSetting(new ServiceSettingUpdate()
            {
                Type = ServiceSettingUpdateType.Update,
                ServiceId = newElement.ServiceId,
                Data = newElement
            });
        }

        internal void RequestLogoRescan()
        {
            serviceListUpdated = true;
        }

        internal void NotifyManualLogoAccepted(int queueItemId)
        {
            autoLogoPendingResolver?.NotifyManualLogoAccepted(queueItemId);
        }

        internal void TryKickAutoLogoPending(QueueItem item)
        {
            autoLogoPendingResolver?.TryKick(item);
        }

        internal void ScheduleEligibleAutoLogoPendingItems()
        {
            autoLogoPendingResolver?.ScheduleEligiblePendingItems();
        }

#region QueueManager
        // アイテム状態の更新をクライアントに通知
        internal Task NotifyQueueItemUpdate(QueueItem item)
        {
            return queueManager.NotifyQueueItemUpdate(item);
        }

        // ペンディング <=> キュー 状態を切り替える
        // ペンディングからキューになったらスケジューリングに追加する
        // notifyItem: trueの場合は、ディレクトリ・アイテム両方の更新通知、falseの場合は、ディレクトリの更新通知のみ
        // 戻り値: 状態が変わった
        internal bool UpdateQueueItem(QueueItem item, List<Task> waits)
        {
            return queueManager.UpdateQueueItem(item, waits);
        }

        internal List<Task> UpdateQueueItems(List<Task> waits)
        {
            return queueManager.UpdateQueueItems(waits);
        }

        internal List<QueueItem> GetQueueSnapshot()
        {
            return queueManager.GetQueueSnapshot();
        }

        internal QueueItem[] GetQueueItems(string srcPath)
        {
            return queueManager.GetQueueSnapshot().Where(s => s.SrcPath == srcPath).ToArray();
        }

        int getItemIdFromWorkerId(int workerId)
        {
            var workers = workerPool.Workers.ToArray();
            return (0 <= workerId && workerId < workers.Length) ? ((TranscodeWorker)workers[workerId]).GetItemId() : -1;
        }

        public Task ChangeItem(ChangeItemData data)
        {
            if (data.ItemId < 0)
            {
                data.ItemId = getItemIdFromWorkerId(data.workerId);
                if (data.ItemId < 0)
                {
                    return Task.FromResult(0);
                }
            }
            return queueManager.ChangeItem(data);
        }

        public Task MoveQueueMany(QueueMoveManyRequest data)
        {
            return queueManager.MoveItems(data);
        }
#endregion

#region Request
        private async Task RequestSetting()
        {
            Debug.Print("[RequestSetting] 設定データの送信を開始します");
            
            try
            {
                // CommonDataの送信
                Debug.Print("[RequestSetting] CommonDataの準備を開始します");
                var commonData = new CommonData() {
                    Setting = AppData_.setting,
                    UIState = UIState_,
                    JlsCommandFiles = JlsCommandFiles,
                    MainScriptFiles = MainScriptFiles,
                    PostScriptFiles = PostScriptFiles,
                    CpuClusters = affinityCreator.GetClusters(),
                    ServerInfo = new ServerInfo()
                    {
                        HostName = Dns.GetHostName(),
                        MacAddress = ClientManager?.GetMacAddress(),
                        Version = Version,
                        Platform = Environment.OSVersion.Platform.ToString(),
                        CharSet = Util.AmatsukazeDefaultEncoding.CodePage,
                        LogicalProcessorCount = Environment.ProcessorCount,
                        RestApiPort = restApiHost?.Port ?? 0
                    },
                    AddQueueBatFiles = AddQueueBatFiles,
                    PreBatFiles = PreBatFiles,
                    PreEncodeBatFiles = PreEncodeBatFiles,
                    PostBatFiles = PostBatFiles,
                    QueueFinishBatFiles = QueueFinishBatFiles,
                    FinishSetting = AppData_.finishSetting
                };
                Debug.Print($"[RequestSetting] CommonDataの準備が完了しました (JlsCommandFiles: {JlsCommandFiles?.Count ?? 0}件, MainScriptFiles: {MainScriptFiles?.Count ?? 0}件, PostScriptFiles: {PostScriptFiles?.Count ?? 0}件)");
                
                await Client.OnCommonData(commonData);
                Debug.Print("[RequestSetting] CommonDataの送信が完了しました");

                // プロファイル
                Debug.Print("[RequestSetting] プロファイルの送信を開始します");
                Debug.Print("[RequestSetting] プロファイルをクリアします");
                await Client.OnProfile(new ProfileUpdate()
                {
                    Type = UpdateType.Clear
                });
                Debug.Print("[RequestSetting] プロファイルのクリアが完了しました");
                
                var profileArray = profiles.Values.ToArray();
                Debug.Print($"[RequestSetting] {profileArray.Length}件のプロファイルを送信します");
                for (int i = 0; i < profileArray.Length; i++)
                {
                    var profile = profileArray[i];
                    Debug.Print($"[RequestSetting] プロファイル送信中 ({i + 1}/{profileArray.Length}): {profile.Name}");
                    await Client.OnProfile(new ProfileUpdate() {
                        Profile = profile,
                        Type = UpdateType.Update
                    });
                }
                Debug.Print("[RequestSetting] プロファイルの送信が完了しました");

                // 自動選択
                Debug.Print("[RequestSetting] 自動選択の送信を開始します");
                Debug.Print("[RequestSetting] 自動選択をクリアします");
                await Client.OnAutoSelect(new AutoSelectUpdate()
                {
                    Type = UpdateType.Clear
                });
                Debug.Print("[RequestSetting] 自動選択のクリアが完了しました");
                
                var autoSelectArray = autoSelects.Values.ToArray();
                Debug.Print($"[RequestSetting] {autoSelectArray.Length}件の自動選択を送信します");
                for (int i = 0; i < autoSelectArray.Length; i++)
                {
                    var profile = autoSelectArray[i];
                    Debug.Print($"[RequestSetting] 自動選択送信中 ({i + 1}/{autoSelectArray.Length}): {profile.Name}");
                    await Client.OnAutoSelect(new AutoSelectUpdate()
                    {
                        Profile = profile,
                        Type = UpdateType.Update
                    });
                }
                Debug.Print("[RequestSetting] 自動選択の送信が完了しました");

                // MakeScriptDataの送信
                Debug.Print("[RequestSetting] MakeScriptDataの送信を開始します");
                await Client.OnCommonData(new CommonData()
                {
                    MakeScriptData = AppData_.scriptData,
                });
                Debug.Print("[RequestSetting] MakeScriptDataの送信が完了しました");
                
                Debug.Print("[RequestSetting] 設定データの送信が正常に完了しました");
            }
            catch (Exception ex)
            {
                Debug.Print($"[RequestSetting] 設定データの送信でエラーが発生しました: {ex.Message}");
                throw;
            }
        }

        private Task RequestQueue()
        {
            return Client.OnUIData(new UIData()
            {
                QueueData = new QueueData()
                {
                    Items = queueManager.GetQueueSnapshot()
                }
            });
        }

        private Task RequestLog()
        {
            return Client.OnUIData(new UIData()
            {
                LogData = logData
            });
        }

        private Task RequestCheckLog()
        {
            return Client.OnUIData(new UIData()
            {
                CheckLogData = checkLogData
            });
        }

        private Task RequestConsole()
        {
            return Task.WhenAll(workerPool.Workers.Cast<TranscodeWorker>().Select(w =>
                Client.OnUIData(new UIData()
                {
                    ConsoleData = new ConsoleData()
                    {
                        index = w.Id,
                        text = w.TextLines
                    },
                    EncodeState = w.State
                })).Concat(new Task[] { Client.OnUIData(new UIData()
                {
                    ConsoleData = new ConsoleData()
                    {
                        index = -1,
                        text = queueManager.TextLines
                    }
                }) }));
        }

        internal Task RequestUIState()
        {
            return Client.OnCommonData(new CommonData()
            {
                UIState = UIState_
            });
        }

        internal Task RequestState()
        {
            return RequestState(null);
        }

        private void PlaySound(string name)
        {
            try
            {
                var localClientRunning = ClientManager?.HasLocalClient() ?? true;
                if (localClientRunning == false)
                {
                    Util.PlayRandomSound(Path.Combine("sound", name));
                }
            }
            catch (Exception e)
            {
                // 通知音の失敗でエンコード結果を変更せず、状態通知を続行する。
                Util.AddLog("通知音の処理に失敗: " + name, e);
            }
        }

        internal Task RequestState(StateChangeEvent? changeEvent)
        {
            var workers = workerPool.Workers.OfType<TranscodeWorker>().ToArray();
            QueuePaused = workerPool.IsPaused;
            EncodePaused = workers.All(w => w.Suspended);
            var state = new State()
            {
                Pause = workerPool.UserPaused,
                Suspend = workers.All(w => w.UserSuspended),
                EncoderSuspended = workers.Select(w => w.UserSuspended).ToArray(),
                Running = nowEncoding,
                ScheduledPause = workerPool.ScheduledPaused,
                MaintenancePaused = workerPool.MaintenancePaused,
                ScheduledSuspend = workers.FirstOrDefault()?.ScheduledSuspended ?? false,
                Progress = Progress
            };
            if(changeEvent != null)
            {
                switch (changeEvent)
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
            return Client.OnUIData(new UIData()
            {
                State = state,
                StateChangeEvent = changeEvent
            });
        }

        internal Task RequestFreeSpace()
        {
            RefrechDiskSpace();
            return Client.OnCommonData(new CommonData()
            {
                Disks = diskMap.Values.ToList()
            });
        }

        private async Task RequestServiceSetting()
        {
            var serviceMap = AppData_.services.ServiceMap;
            await Client.OnServiceSetting(new ServiceSettingUpdate()
            {
                Type = ServiceSettingUpdateType.Clear
            });
            foreach (var service in serviceMap.Values.ToArray())
            {
                await Client.OnServiceSetting(new ServiceSettingUpdate()
                {
                    Type = ServiceSettingUpdateType.Update,
                    ServiceId = service.ServiceId,
                    Data = service
                });
            }
        }

        public async Task Request(ServerRequest req)
        {
            Debug.Print($"[Server] Request受信: {req.ToDebugString()}");
            
            try
            {
                if ((req & ServerRequest.Setting) != 0)
                {
                    Debug.Print("[Server] Setting要求を処理中...");
                    await RequestSetting();
                    Debug.Print("[Server] Setting要求の処理が完了しました");
                }
                if ((req & ServerRequest.Queue) != 0)
                {
                    Debug.Print("[Server] Queue要求を処理中...");
                    await RequestQueue();
                    Debug.Print("[Server] Queue要求の処理が完了しました");
                }
                if ((req & ServerRequest.Log) != 0)
                {
                    Debug.Print("[Server] Log要求を処理中...");
                    await RequestLog();
                    Debug.Print("[Server] Log要求の処理が完了しました");
                }
                if ((req & ServerRequest.CheckLog) != 0)
                {
                    Debug.Print("[Server] CheckLog要求を処理中...");
                    await RequestCheckLog();
                    Debug.Print("[Server] CheckLog要求の処理が完了しました");
                }
                if ((req & ServerRequest.Console) != 0)
                {
                    Debug.Print("[Server] Console要求を処理中...");
                    await RequestConsole();
                    Debug.Print("[Server] Console要求の処理が完了しました");
                }
                if ((req & ServerRequest.State) != 0)
                {
                    Debug.Print("[Server] State要求を処理中...");
                    await RequestState();
                    Debug.Print("[Server] State要求の処理が完了しました");
                }
                if ((req & ServerRequest.FreeSpace) != 0)
                {
                    Debug.Print("[Server] FreeSpace要求を処理中...");
                    await RequestFreeSpace();
                    Debug.Print("[Server] FreeSpace要求の処理が完了しました");
                }
                if ((req & ServerRequest.ServiceSetting) != 0)
                {
                    Debug.Print("[Server] ServiceSetting要求を処理中...");
                    await RequestServiceSetting();
                    Debug.Print("[Server] ServiceSetting要求の処理が完了しました");
                }
                
                Debug.Print($"[Server] Request処理が正常に完了しました: {req.ToDebugString()}");
            }
            catch (Exception ex)
            {
                Debug.Print($"[Server] Request処理でエラーが発生しました: {req.ToDebugString()}, エラー: {ex.Message}");
                throw;
            }
        }
#endregion

        public Task RequestLogFile(LogFileRequest req)
        {
            if (req.LogItem != null)
            {
                return Client.OnLogFile(ReadLogFIle(req.LogItem.EncodeStartDate));
            }
            else if (req.CheckLogItem != null)
            {
                return Client.OnLogFile(ReadCheckLogFIle(req.CheckLogItem.CheckStartDate));
            }
            return Task.FromResult(0);
        }

        public Task RequestLogFilePath(LogFileRequest req)
        {
            string path = null;
            if (req?.LogItem != null)
            {
                path = Path.GetFullPath(GetLogFileBase(req.LogItem.EncodeStartDate) + ".txt");
            }
            else if (req?.CheckLogItem != null)
            {
                path = Path.GetFullPath(GetCheckLogFileBase(req.CheckLogItem.CheckStartDate) + ".txt");
            }
            return Client.OnLogFilePath(new LogFilePathResponse()
            {
                RequestId = req?.RequestId,
                Path = path
            });
        }

        public Task RequestDrcsImages()
        {
            return drcsManager.RequestDrcsImages();
        }

        public async Task SetServiceSetting(ServiceSettingUpdate update)
        {
            var serviceMap = AppData_.services.ServiceMap;
            var message = "サービスが見つかりません";
            if (!serviceMap.ContainsKey(update.ServiceId) &&
                update.Type == ServiceSettingUpdateType.Update &&
                update.Data != null)
            {
                // 未登録ServiceIdへのUpdateは新規追加として扱う
                if (update.Data.LogoSettings == null)
                {
                    update.Data.LogoSettings = new List<LogoSetting>();
                }
                serviceMap[update.ServiceId] = update.Data;
                settingUpdated = true;
                message = "サービス「" + update.Data.ServiceName + "」を追加しました";
            }
            else if(serviceMap.ContainsKey(update.ServiceId))
            {
                if (update.Type == ServiceSettingUpdateType.Update)
                {
                    var old = serviceMap[update.ServiceId];
                    if (old.LogoSettings.Count == update.Data.LogoSettings.Count)
                    {
                        // ロゴのExitsフラグだけはこちらのデータを継承させる
                        for (int i = 0; i < old.LogoSettings.Count; i++)
                        {
                            update.Data.LogoSettings[i].Exists = old.LogoSettings[i].Exists;
                        }
                        serviceMap[update.ServiceId] = update.Data;

                        var waits = new List<Task>();
                        UpdateQueueItems(waits);
                        await Task.WhenAll(waits);
                        message = "サービス「" + update.Data.ServiceName + "」の設定を更新しました";
                    }
                }
                else if (update.Type == ServiceSettingUpdateType.AddNoLogo)
                {
                    var service = serviceMap[update.ServiceId];
                    service.LogoSettings.Add(MakeNoLogoSetting(update.ServiceId));
                    update.Type = ServiceSettingUpdateType.Update;
                    update.Data = service;
                    message = "サービス「" + service.ServiceName + "」にロゴなしを追加しました";
                }
                else if (update.Type == ServiceSettingUpdateType.Remove)
                {
                    var service = serviceMap[update.ServiceId];
                    serviceMap.Remove(update.ServiceId);
                    update.Data = null;
                    message = "サービス「" + service.ServiceName + "」を削除しました";
                }
                else if (update.Type == ServiceSettingUpdateType.RemoveLogo)
                {
                    var service = serviceMap[update.ServiceId];
                    service.LogoSettings.RemoveAt(update.RemoveLogoIndex);
                    update.Type = ServiceSettingUpdateType.Update;
                    update.Data = service;
                    message = "サービス「" + service.ServiceName + "」のロゴを削除しました";
                }
                settingUpdated = true;
            }
            await Client.OnServiceSetting(update);
        }

        private AMTContext amtcontext = new AMTContext();
        public Task RequestLogoData(string fileName)
        {
            if(fileName == LogoSetting.NO_LOGO)
            {
                return NotifyError("不正な操作です", false);
            }
            string logopath = GetLogoFilePath(fileName);
            try
            {
                var logofile = new LogoFile(amtcontext, logopath);
                return Client.OnLogoData(new LogoData() {
                    FileName = fileName,
                    ServiceId = logofile.ServiceId,
                    ImageWith = logofile.ImageWidth,
                    ImageHeight = logofile.ImageHeight,
                    Image = logofile.GetImage(0)
                });
            }
            catch(IOException exception)
            {
                return FatalError(
                    "ロゴファイルを開けません。パス:" + logopath, exception);
            }
        }

        internal byte[] ReadLogoImagePng(string fileName, byte bg = 0)
        {
            if (fileName == LogoSetting.NO_LOGO)
            {
                return null;
            }
            string logopath = GetLogoFilePath(fileName);
            var logofile = new LogoFile(amtcontext, logopath);
            var image = logofile.GetImage(bg);
            using (var ms = new MemoryStream())
            {
                BitmapManager.SaveBitmapAsPng(image, ms);
                return ms.ToArray();
            }
        }

        internal bool TryGetLogoImageSize(string fileName, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (string.IsNullOrEmpty(fileName) || fileName == LogoSetting.NO_LOGO)
            {
                return false;
            }
            try
            {
                string logopath = GetLogoFilePath(fileName);
                using (var logofile = new LogoFile(amtcontext, logopath))
                {
                    width = logofile.ImageWidth;
                    height = logofile.ImageHeight;
                    return true;
                }
            }
            catch (IOException)
            {
                return false;
            }
        }

        public Task AddDrcsMap(DrcsImage recvitem)
        {
            return drcsManager.AddDrcsMap(recvitem);
        }

        public Task EndServer()
        {
            finishRequested?.Invoke();
            return Task.FromResult(0);
        }

        public static bool IsExecutableByCurrentUser(string path)
        {
            if (!System.IO.File.Exists(path))
                return false;

            if (Util.IsServerWindows())
            {
                return true; // Windowsでは、ファイルが存在するかどうかを確認するだけで十分
            }
            // Linuxでは、ファイルが実行可能かどうかを確認する
            try {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "/bin/sh",
                    Arguments = $"-c \"test -x '{path}'\"",
                    RedirectStandardOutput = false,
                    RedirectStandardError = false,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using (var process = System.Diagnostics.Process.Start(psi))
                {
                    process.WaitForExit();
                    return process.ExitCode == 0;
                }
            } catch (Exception) {
                return false;
            }
        }
    }
}
