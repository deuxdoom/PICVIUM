Picvium toolbar icon themes / Picvium 도구 모음 아이콘 테마
==========================================================

Choose a theme in Tools > Icon Theme. It applies at once, without restarting.
도구 > 아이콘 테마에서 고르면 재시작 없이 바로 적용됩니다.

Where themes live / 테마 위치
- The "themes" folder beside Picvium.exe (portable use), and the "themes" folder in the settings folder when
  Picvium is installed. Tools > Icon Theme > Open Theme Folder opens the folder for your themes.
- Picvium.exe 옆의 "themes" 폴더(포터블), 설치형은 설정 폴더 안의 "themes" 폴더도 읽습니다.
  도구 > 아이콘 테마 > 테마 폴더 열기로 열 수 있습니다.

A theme is ONE .theme file, containing a ZIP archive. Copy MyTheme.theme into the themes folder, then select it
in Tools > Icon Theme. The filename without .theme is its stable ID; the menu uses the name in theme.json.
테마 하나는 ZIP 형식의 .theme 파일 하나입니다. MyTheme.theme를 themes 폴더에 복사하고 도구 > 아이콘 테마에서
선택하세요. 확장자를 뺀 파일명이 테마 ID이고 메뉴에는 theme.json의 이름이 표시됩니다.
The app reads the archive directly, without unpacking files beside the executable.
앱은 압축 파일을 직접 읽으므로 실행 폴더에 낱개 아이콘 파일을 풀지 않습니다.

  MyTheme.theme (ZIP)
    theme.json
    file.open.svg          <- icon for the command "file.open"
    view.zoomIn.png
    ...

Make a theme / 테마 만들기
1. Work in a folder containing theme.json and your SVG/PNG icons. The files may be at the ZIP's top level or
   inside one folder; deeper folders are not read.
   작업 폴더에 theme.json과 직접 만든 SVG/PNG 아이콘을 넣습니다. ZIP 최상위나 폴더 한 겹만 사용하세요.
2. ZIP those files, then rename MyTheme.zip to MyTheme.theme. Use ZIP compression, not 7z/RAR.
   파일을 ZIP으로 압축하고 MyTheme.zip의 확장자를 .theme로 바꿉니다. 7z/RAR 형식은 지원하지 않습니다.
3. Share just MyTheme.theme. Recipients copy that one file into themes/ and select it from the menu.
   MyTheme.theme 하나만 배포하면 됩니다. 받는 사람도 파일 하나를 themes/에 복사해 메뉴에서 선택합니다.
Keep the same filename/ID when updating a theme so the saved selection still works.
테마를 갱신할 때 파일명/ID를 유지하면 저장된 테마 선택이 이어집니다.

Legacy folders, .zip and .pvtheme still load. Within the same themes folder, a valid .theme file takes precedence
over a legacy theme with the same ID. No existing user theme is converted or deleted.
기존 폴더/.zip/.pvtheme도 호환용으로 읽습니다. 같은 themes 폴더에 동일 ID가 있으면 정상 .theme 파일을 우선합니다.

theme.json
  {
    "format": 1,                      required, always 1
    "kind": "icons",                  optional
    "name": "My Theme",               required, shown in the menu
    "names": { "ko": "내 테마" },     optional, per UI language (ko, en, es, ja, zh-Hans, zh-Hant, fr, it, ru)
    "author": "Your name",            optional, shown after the name
    "version": "1.0",                 optional
    "license": "CC BY 4.0",           optional, for your users
    "icons": { "view.zoomIn": "zoom-in.svg" }   optional; otherwise <command>.svg or <command>.png
  }

Icons / 아이콘
- SVG (recommended, drawn sharp at every display scale) or PNG (at least 40x40 recommended). Square, 20x20 design grid.
- Each file at most 512 KiB, at most 256 icons, PNG at most 1024 pixels per side, theme.json at most 64 KiB.
- SVG must be self-contained: no scripts, no external files or links (embedded data: images are allowed).
- A missing or damaged icon simply shows Picvium's built-in icon; a theme without a valid theme.json is not listed.
- 아이콘이 없거나 손상되면 그 명령만 기본 아이콘으로 표시됩니다. theme.json이 올바르지 않으면 목록에 나오지 않습니다.

Command IDs / 명령 ID
  file.open             Open                     열기
  file.openFolder       Open Folder              폴더 열기
  file.saveAs           Save As                  다른 이름으로 저장
  nav.prev              Previous Image           이전 이미지
  nav.next              Next Image               다음 이미지
  view.zoomIn           Zoom In                  확대
  view.zoomOut          Zoom Out                 축소
  view.fit              Fit to Window            창에 맞춤
  view.actualSize       Actual Size              실제 크기
  edit.rotateCcw        Rotate Left              왼쪽으로 회전
  edit.rotateCw         Rotate Right             오른쪽으로 회전
  edit.resize           Resize                   크기 변경
  edit.crop             Crop                     자르기
  view.fullScreen       Full Screen              전체 화면
  panel.metadata        Information Panel        정보 패널
  view.thumbnails       Thumbnail Strip          썸네일 줄
  ai.upscale            AI Upscale               AI 업스케일
  batch.convert         Batch Convert            일괄 변환
  view.playPause        Play (animation)         재생
  view.playPause.pause  Pause (animation)        일시정지 (play and pause are used as a pair)
  view.previousPage     Previous Page            이전 페이지
  view.nextPage         Next Page                다음 페이지
  app.settings          Settings                 환경설정
  app.customizeToolbar  Customize Toolbar        도구 모음 사용자 지정

"default.theme" is Picvium's own theme. To start a new theme, copy it under a NEW filename, rename the copy to
.zip and extract it for editing, then ZIP the edited files into YourTheme.theme. Reserve default.theme for Picvium.
Picvium's icons remain Picvium's (License.md); replace them with your own drawings before sharing your theme.
"default.theme"는 Picvium 기본 테마입니다. 다른 파일명으로 복사한 뒤 사본의 확장자를 .zip으로 바꾸고 압축을 풀어
편집한 다음 YourTheme.theme로 다시 묶으세요. default.theme는 앱 기본 테마용 이름이므로 새 테마에 쓰지 마세요.
공유하기 전 Picvium 아이콘을 직접 그린 아이콘으로 바꾸세요(Picvium 아이콘의 권리는 License.md를 따릅니다).
