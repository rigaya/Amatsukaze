project('AmatsukazeCLI', ['c', 'cpp'],
  version : '1.0.0',
  default_options : ['warning_level=1', 'cpp_std=c++17']
)

is_x86 = host_machine.cpu_family() == 'x86' or host_machine.cpu_family() == 'x86_64'

# スクリプトディレクトリの設定
scripts_dir = meson.current_source_dir() / 'scripts'

# コンパイラフラグ
cpp_comp = meson.get_compiler('cpp')
cpp_args = []
if cpp_comp.get_id() == 'gcc' or cpp_comp.get_id() == 'clang'
  # ターゲット個別の cpp_args を付けない翻訳単位にも常に通す。
  add_project_arguments(
    '-Wno-unused-function',
    '-Wno-unknown-pragmas',
    '-Wno-unused-variable',
    language : ['c', 'cpp'],
  )
  cpp_args += ['-pthread', '-Wno-multichar', '-Wno-unused-parameter', '-Wno-unused-but-set-variable']
endif
cpp_args += ['-DENABLE_X86_SIMD=' + (is_x86 ? '1' : '0')]

# SIMD 拡張命令セット用のコンパイルフラグ
sse2_args = cpp_args + ['-msse2']
ssse3_args = cpp_args + ['-mssse3']
sse41_args = cpp_args + ['-msse4.1']
avx_args = cpp_args + ['-mavx', '-mpopcnt']
avx2_args = cpp_args + ['-mavx2', '-mfma', '-mpopcnt', '-mbmi', '-mbmi2']
avx512_args = cpp_args + ['-mavx512f', '-mavx512bw', '-mfma', '-mpopcnt', '-mbmi', '-mbmi2']

# 依存ライブラリ
ffmpeg_dep = [
  dependency('libavcodec', required : true),
  dependency('libavformat', required : true),
  dependency('libavutil', required : true),
  dependency('libswscale', required : true),
  dependency('libswresample', required : true),
]

# libjpeg-turbo (TurboJPEG API)
turbojpeg_dep = dependency('libturbojpeg', required : true)

# ARIB字幕描画とフォント依存は静的リンクする
aribcaption_pkg_dep = dependency('libaribcaption', required : true, static : true)
if host_machine.system() == 'linux'
  # 上流pcの-lstdc++まで静的化すると、本体と呼出側でC++ランタイムが二重になる。
  # コンパイル設定を保持し、字幕本体とフォント依存だけを静的にリンクする。
  aribcaption_archive = meson.get_compiler('cpp').find_library('aribcaption',
    dirs : aribcaption_pkg_dep.get_variable(pkgconfig : 'libdir'), static : true)
  aribcaption_dep = declare_dependency(
    dependencies : [
      aribcaption_pkg_dep.partial_dependency(compile_args : true, includes : true),
      aribcaption_archive,
      dependency('fontconfig', required : true, static : true),
    ],
  )
else
  aribcaption_dep = aribcaption_pkg_dep
endif

# glibc 2.34未満では dlopen/dlsym/dladdr が libdl にあるため、明示的にリンクする。
# 2.34以降はlibc本体へ統合され、libdlは互換用の空ライブラリになるので付けても害はない。
dl_dep = dependency('', required : false)
if host_machine.system() != 'windows'
  dl_dep = meson.get_compiler('cpp').find_library('dl', required : false)
endif

# 本体を動的ロードするCLIは、glibc 2.31でlibstdc++が起動時にpthreadの弱参照を
# 解決できるよう、リンク時にlibpthreadを保持する。
native_loader_link_args = []
if host_machine.system() == 'linux'
  native_loader_link_args = ['-Wl,--push-state,--no-as-needed', '-lpthread', '-Wl,--pop-state']
endif

# プラットフォーム依存ライブラリ
zlib_dep = dependency('', required : false)
if host_machine.system() != 'windows'
  zlib_dep = dependency('zlib', required : true, static : true)
endif

if host_machine.system() == 'windows'
else
  # AviSynth依存関係を追加
  avisynth_dep = dependency('avisynth', required : false)
  if not avisynth_dep.found()
    # pkg-configで見つからない場合、手動で検索を試みる
    avisynth_cpp = meson.get_compiler('cpp')
    avisynth_dep = avisynth_cpp.find_library('avisynth', required : false)
    
    if not avisynth_dep.found()
      # それでも見つからない場合、ヘッダーのみの依存関係を作成
      avisynth_inc = include_directories('/usr/include/avisynth')
      avisynth_dep = declare_dependency(include_directories : avisynth_inc)
      message('AviSynth library not found, using header-only dependency')
    else
      message('AviSynth library found via manual search')
    endif
  else
    message('AviSynth library found via pkg-config')
  endif
endif

# Linuxではシステムのlibfaadを使用する代わりに、常に内部のlibfaadを使用
subdir('libfaad')
faad_dep = libfaad_dep

# バージョン情報の取得とVersion.hの生成
git = find_program('git')

version_h = custom_target('version_h',
  output : 'Version.h',
  command : [
    'sh', '-c',
    '''
    version_full=$(git describe --tags) && \
    version_short=$(git describe --abbrev=0 --tags) && \
    version_product=$(echo $version_short | tr '.' ',') && \
    printf '#define AMATSUKAZE_VERSION "%s"' "$version_full" > @OUTPUT@ && \
    echo "" >> @OUTPUT@ && \
    echo "#define AMATSUKAZE_PRODUCTVERSION $version_product" >> @OUTPUT@
    '''
  ],
  build_by_default : true
)

# Version.hの依存関係を追加
version_dep = declare_dependency(sources: version_h)

# サブディレクトリ
subdir('common')
subdir('TVCaptionMod2/Caption_src')
subdir('Amatsukaze')
subdir('AmatsukazeCLI')
subdir('AmatsukazeGenLogo')
subdir('tests/native')

## C#プロジェクトのビルドを追加（Linux対応）
#if get_option('build_csharp_projects')
#  dotnet = find_program('dotnet', required : false)
#  
#  if dotnet.found()
#    message('dotnet found, will build C# projects using solution file')
#    
#    # ビルド設定（リリースビルドと出力先ディレクトリを指定）
#    solution_file = meson.current_source_dir() / 'AmatsukazeLinux.sln'
#    output_dir = meson.current_build_dir()
#    
#    # ソリューションファイルをビルド
#    amatsukaze_cs_targets = custom_target('AmatsukazeLinux',
#      output : ['AmatsukazeServer.dll', 'AmatsukazeServerCLI.dll', 'AmatsukazeAddTask.dll'],
#      command : [
#        dotnet, 'build',
#        solution_file,
#        '-c', 'Release'
#      ],
#      build_by_default : true
#    )
#  else
#    message('dotnet not found, skipping C# projects')
#  endif
#endif
