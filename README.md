# OrbitRender

https://github.com/imnyang/OrbitRender/blob/main/README.en.md

OrbitRender는 A Dance of Fire and Ice(ADOFAI)의 커스텀 레벨을 영상으로 렌더링하는 Unity Mod Manager 모드입니다.

해상도, FPS, 비트레이트, 인코더 등을 직접 설정할 수 있으며, 게임을 실시간으로 녹화하지 않고 프레임 단위로 렌더링합니다.

## 주요 기능

- **영상 렌더링** — 최대 1024 Target FPS, 240 Video FPS 및 사용자 지정 해상도
- **다양한 인코더** — H.264, HEVC, VP9, AV1, ProRes, FFV1 (무손실) 및 NVIDIA NVENC, Intel QSV, AMD AMF, VAAPI, Vulkan, Apple VideoToolbox 지원
- **오디오 캡처** — 게임 오디오를 함께 캡처하고 AAC 또는 Opus로 인코딩하며, MKV·MOV에서는 FLAC(무손실)도 선택 가능
- **BGA Mode** — 타일, 행성, 게임플레이 효과와 타격음을 제외하고 배경만 렌더링
- **프리셋** — 기본 제공 프리셋과 사용자 지정 프리셋 저장
- **실시간 진행 상황** — 렌더 속도, 진행률, 예상 완료 시간, 미리보기 및 완료 화면의 영상 재생
- **RPC API** — 로컬 HTTP API를 통한 렌더링 자동화
- **자동 업데이트** — GitHub 정식 릴리즈를 확인하고 업데이트

Windows, macOS, Linux를 지원합니다.

## 인코더 참고

ProRes는 `prores_ks` 소프트웨어 인코더와 사용 가능한 `prores_videotoolbox` Apple 하드웨어 인코더를 지원합니다. macOS의 자동 선택은 실제 인코딩 검사에 통과한 VideoToolbox를 우선합니다. 내보내기 창의 인코딩 탭에서 Proxy, LT, Standard, HQ, 4444, 4444 XQ를 선택할 수 있으며 기본값은 HQ입니다. 컨테이너는 자동(MOV), MOV 또는 MKV를 선택하세요. 비트레이트·인코딩 속도·비트 깊이 대신 프로파일을 사용하며, 프로파일은 기본 설정과 사용자 프리셋에 저장됩니다. 422 계열은 10-bit 4:2:2를 출력하고 4444 계열은 캡처된 알파를 보존합니다. 원본 캡처는 8-bit RGB/RGBA이므로 출력 포맷이 원본의 정밀도를 늘리지는 않습니다.

macOS에서는 H.264와 HEVC도 Apple VideoToolbox(`h264_videotoolbox`, `hevc_videotoolbox`)로 인코딩할 수 있습니다. 인코딩 검사를 통과하면 선택지에 나타나고, 자동 선택은 다른 OS의 GPU 인코더처럼 이를 우선합니다. VideoToolbox H.264는 10-bit를 지원하지 않으므로 10-bit H.264는 소프트웨어(`libx264`)로 인코딩하고, 10-bit HEVC는 Main 10으로 인코딩합니다.

FFV1은 모든 픽셀이 그대로 보존되는 무손실 코덱입니다. 소프트웨어 인코딩으로 MKV에 기록되며 비트레이트와 인코딩 속도 설정이 적용되지 않습니다. FFmpeg 빌드와 GPU가 Vulkan FFV1 인코더(`ffv1_vulkan`)를 제공하면 사용 가능 여부 확인을 통과한 뒤 선택지에 나타나고, 자동 선택은 이를 우선합니다 — 이 경로는 RGB 표면을 그대로 업로드해 크로마 정보까지 완전히 보존합니다. 오디오도 FLAC(무손실)을 선택할 수 있습니다. 파일이 매우 크므로 편집·재인코딩용 마스터 영상으로 사용하는 것이 좋습니다.

AV1 소프트웨어 인코딩은 `libsvtav1`을 우선 사용하며, FFmpeg 빌드에 SVT-AV1이 없으면 `libaom-av1`으로 자동 전환합니다. 8-bit 4:2:0 출력은 가능한 경우 GPU에서 NV12로 변환해 readback과 FFmpeg 입력을 줄이고, GPU·셰이더·색 공간·해상도·인코더가 이를 지원하지 않으면 RGB 입력으로 자동 대체합니다. 10-bit, ProRes, Vulkan FFV1 출력은 RGB 입력을 사용합니다.

## 설치

1. [Releases](../../releases)에서 최신 버전을 다운로드합니다.
2. 압축을 풀고 모드 폴더를 `A Dance of Fire and Ice/Mods/`에 넣습니다.
3. Unity Mod Manager가 설치된 상태에서 게임을 실행합니다.

렌더링에는 FFmpeg가 필요합니다. 설치되어 있지 않으면 게임 시작 시에는 아무 창도 뜨지 않고, 렌더 버튼을 누른 시점에 자동 설치 여부를 묻습니다. 설치 위치는 `A Dance of Fire and Ice/ffmpeg/<플랫폼>/`입니다. 기존 `Mods/OrbitRender/FFmpeg/` 또는 `Mods/TUFReplay/FFmpeg/`, macOS에서 이전 버전이 설치한 `ADanceOfFireAndIce.app/Contents/ffmpeg/`에 있는 파일은 검증 후 공용 위치로 복사해 재사용하며 원본은 삭제하지 않습니다. 직접 지정한 FFmpeg 실행 파일 경로가 있으면 그것을 우선 사용합니다.

FFmpeg는 모드 배포 파일에 포함되어 있지 않습니다.

## 사용법

ADOFAI 에디터에서 커스텀 레벨을 열고 `File → Export Video`를 선택하거나 `F6`을 누릅니다.

오디오 캡처 종료 후 6초 동안 실제 오디오 시계가 정상적으로 흐르는지 확인합니다. 멈춤이 감지되면 게임의 오디오 버퍼를 최대 2048 샘플까지 두 배씩 올리고 게임의 버퍼 변경 알림을 표시합니다. 게임에 저장되는 설정이므로 블루투스 장치 때문에 올라간 버퍼는 유선 장치로 바꿔도 유지됩니다. 일시정지와 0.2초를 넘는 프레임은 감지에서 제외합니다.

기본 출력 폴더는 `~/Videos/A Dance of Fire and Ice/OrbitRender`입니다. F6 내보내기 창 또는 Unity Mod Manager의 OrbitRender 기본 설정에서 **출력 폴더**를 직접 입력하거나 찾아보기로 선택할 수 있습니다. 두 화면은 같은 설정을 사용하며, 입력란을 비우면 기본 폴더를 사용합니다.

내보내기 화면에서 전체·선택 구간의 예상 영상 용량, 임시 파일을 포함한 필요 공간과 디스크 여유 공간을 확인할 수 있습니다. 재생 타이밍이 확정되면 공간을 다시 검사합니다. ProRes와 FFV1 용량은 보수적인 추정치이며 실제 크기와 다를 수 있습니다.

고급 설정의 FFmpeg 프레임 버퍼는 절약(64 MiB), 기본(256 MiB), 처리량 우선(512 MiB)을 지원합니다. CPU 프레임 풀 예산이며 GPU·인코더 메모리는 별도입니다. 한 프레임이 예산보다 크면 최소 한 장을 사용합니다.

렌더 중 게임 창이 5초 이상 포커스되지 않거나 최소화되어 있으면 렌더 속도가 제한될 수 있다는 안내가 표시됩니다. 게임 창을 다시 포커스하면 안내가 사라지고 렌더 속도가 회복됩니다.

영상 인코딩 완료 후 오디오 결합에 실패하면 중간 영상, WAV와 `.recovery.json` 파일을 보존합니다. 오류 창의 **오디오 결합 다시 시도**를 누르거나, 재실행 후 내보내기 고급 설정에서 복구 파일을 선택하세요. 파일 묶음을 같은 폴더에 유지해야 하며, 복구 성공 시 중간 파일은 정리됩니다. 기존 최종 영상은 덮어쓰지 않습니다.

내보내기 입력값의 오류는 항목 아래에 즉시 표시되며, 실행 시 첫 오류가 있는 탭과 입력칸으로 이동합니다. FPS·비트 심도·인코더·오디오 설정에는 설명과 호환성 안내가 표시됩니다.

**목록에 추가** 또는 **작업 목록** 탭에서 현재 맵의 전체·선택 구간 렌더를 여러 설정으로 등록할 수 있습니다. 추가 시 설정과 출력 폴더를 고정하며, 순서 변경·삭제·순차 실행·현재 렌더 후 일시정지를 지원합니다. 실패·취소 시 남은 작업을 보존하고 멈춥니다. 다른 맵으로 바꾸면 자동 실행을 중단합니다. 작업 목록은 게임 실행 동안만 유지됩니다.

내보내기 창에서 완료 화면 표시 여부를 선택할 수 있으며, 완료 화면에서는 `Space`/`K` 재생·일시정지, 방향키 탐색, `,`/`.` 프레임 이동, `F` 플레이어 확대, `Esc` 닫기를 지원합니다.

렌더 오류 창의 **오류 진단 정보 복사**는 실패 내용, 출력 설정, 인코더, 시스템·GPU 정보와 파일 경로를 클립보드에 복사합니다. 외부로 자동 전송하지 않습니다.

다른 모드에서 렌더링을 제어하려면 [C# API 문서](docs/CSharp-API.md)를 참고하세요. 리플레이 렌더는 TUFReplay가 요청하며, 키뷰어·오버레이 모드는 OrbitRender가 아니라 TUFReplay의 `ReplayApi`로 연동합니다([Overlay API 안내](docs/Overlay-API.md)).

## 환경변수

일반 사용에는 필요하지 않고, 문제 진단이나 자동화 환경에서만 씁니다. 게임을 실행하기 전에 설정하세요.

| 변수 | 값 | 효과 |
| --- | --- | --- |
| `ORBITRENDER_DISABLE_UPDATE` | `1` | 시작할 때 업데이트 확인을 건너뜁니다. |
| `ORBITRENDER_GPU_NV12` | `0` | 8-bit 4:2:0 출력의 GPU NV12 변환을 끄고 RGB 입력을 사용합니다. 설정하지 않으면 지원될 때 자동으로 사용합니다. |
| `ORBITRENDER_GPU_FLIP` | `1` | `h264_nvenc`와 Direct3D 11에서 세로 뒤집기를 FFmpeg `vflip` 대신 GPU에서 처리합니다. 비동기 GPU readback이 필요하며 NV12 입력에서는 적용되지 않습니다. 기본값은 꺼짐입니다. |
| `ORBITRENDER_MANUAL_CAMERAS` | `0` 또는 `1` | 시뮬레이션 프레임마다 게임플레이 카메라를 직접 렌더링할지 정합니다. 기본값은 실행 방식에 따라 다릅니다. 헤드리스(batch mode)에서는 켜져 있고 `0`일 때만 꺼지며, 일반 실행에서는 꺼져 있고 `1`일 때만 켜집니다. |

## 빌드

`./build.ps1` 또는 `GAME_DIR="게임 설치 경로" bash ./build.sh`로 빌드합니다. Rider에서 빌드해도 저장소의 `Build/` 폴더에 `OrbitRender-yyyyMMdd-HHmmss-fff.zip`이 자동 생성됩니다. ZIP 최상위에 모드 DLL, `Info.json`, UI 번들이 포함되고 라이선스 파일은 `docs/`에 모입니다. 번역 파일은 모드 DLL에 내장되므로 ZIP에 별도로 넣지 않습니다.

UI Toolkit 번들은 `UiToolkitRuntime/build-assets.ps1` 또는 `UiToolkitRuntime/build-assets.sh`가 Unity Editor로 생성합니다. Unity 경로는 `-UnityEditor`/`--unity`, `UNITY_EDITOR` 환경 변수, `PATH`, Unity Hub 기본 설치 경로 순서로 찾습니다. 빌드 스크립트는 이미 최신인 번들은 다시 만들지 않으며, Debug 빌드는 현재 플랫폼 번들만 요구합니다. bash 빌드는 기본적으로 모든 운영체제의 번들을 포함하고, 현재 운영체제용만 빌드하려면 `--for-this-machine`을 붙입니다. `UI_PLATFORMS`(bash) 또는 `-UiPlatforms`(PowerShell)로 플랫폼을 직접 지정하거나 CI의 `ui-bundles` 아티팩트를 받아 `OrbitRender/bin/Release/ui/`에 풀어 놓으면 Unity 설치 없이 C#만 빌드할 수 있습니다.

## License

OrbitRender is licensed under the [MIT License](./LICENSE).
