# FoxDrop macOS 1.7.2

Mac용 FoxDrop입니다(예전 이름: Fanak). 앱 파일과 설정 폴더는 자동 업데이트가 이어지도록 예전 이름을 그대로 씁니다. Apple Silicon(M 시리즈), macOS 15 이상을 대상으로 빌드합니다.

## 설치 및 사용

1. GitHub Releases에서 `Fanak_macOS_arm64_ver1.7.2.dmg`를 내려받아 엽니다. 디스크 이미지 창에서 `FoxDrop`(파일 이름은 `Fanak.app`)을 **Applications**(응용 프로그램) 아이콘으로 드래그합니다. 복사가 끝나면 디스크 이미지를 추출하고 응용 프로그램 폴더에서 FoxDrop을 실행합니다.
2. FoxDrop을 실행하고 Finder에서 파일을 창으로 끌어오거나 파일 선택을 누릅니다. Dock의 FoxDrop 아이콘 위에 파일을 놓아 파일을 가져올 수도 있습니다.
3. 고른 파일에 쓸 수 있는 작업이 두 묶음(다른 형식으로 저장, 편집·도구)으로 나타납니다. 이름에 "…"가 붙은 작업은 설정 창이 먼저 열리고 나머지는 바로 시작합니다. 원본 파일을 유지하며 결과는 원본과 같은 폴더에 새 이름으로 저장됩니다.
4. 메뉴 막대의 FoxDrop 아이콘으로 창을 열거나, Finder에서 파일을 끄는 도중 단축키 `⌘⇧F`(기본값)를 누르면 커서 근처의 원형 빠른 메뉴에 파일을 놓을 수 있습니다. 위쪽 묶음은 형식 변환, 아래쪽 묶음은 편집·도구이며, "더 보기…"에 놓으면 창에서 나머지 작업을 고릅니다.
5. 설정 → 메뉴 호출 키 → 변경을 누른 후 원하는 키 한 개 또는 최대 세 개를 동시에 누르고 놓으면 등록됩니다. 기본값 버튼으로 복원할 수 있습니다. Esc는 등록을 취소하며 Caps Lock, Fn/Globe 등 시스템 키는 제외됩니다. 새 단축키는 설정 저장 후 적용됩니다. 전역 단축키 사용에는 macOS의 입력 모니터링 권한이 필요할 수 있습니다. 설정의 **입력 권한 확인**을 누르면 권한이 없을 때 해당 시스템 설정 화면이 열립니다. 업데이트 뒤 권한이 켜져 있는데도 단축키가 동작하지 않으면 목록에서 FoxDrop(또는 Fanak)을 지우고 다시 추가한 다음 앱을 다시 실행하세요.
6. 메뉴 막대의 업데이트 확인으로 최신 버전을 확인합니다. 자동 확인 여부는 설정에서 변경할 수 있습니다. 업데이트를 승인하면 공식 GitHub DMG의 SHA-256, 번들 식별자와 코드 서명을 확인한 뒤 앱을 교체하고 재시작합니다. 설치 위치에 쓰기 권한이 필요합니다.

FoxDrop은 Apple 개발자 공증을 받지 않은 배포본입니다. macOS가 첫 실행 시 앱 확인 경고를 표시할 수 있으니 GitHub의 공식 배포 파일인지 확인하세요. [Apple의 앱 실행 안내](https://support.apple.com/ko-kr/102445)를 참고할 수 있습니다.

## 제공 기능

| 기능 | Mac에서의 사용 |
|---|---|
| 이미지 변환 | PNG, JPG, TIFF, BMP, GIF, WebP, HEIC 읽기·저장 및 50% 즉시 축소 |
| AI 배경 제거 | 로컬 U²-Net 피사체 분리, 투명 PNG 미리 보기, 여백 자동 자르기 |
| 동영상·오디오 | MP4/MOV/WebM, MP3/WAV, 애니메이션 GIF, 첫 프레임 PNG, 720p/1080p, 영상 압축, 무음 |
| PDF 내보내기 | 다단 읽기 순서 및 표를 복원한 편집 가능한 DOCX·TXT·Markdown, 원본 페이지 이미지 기반 레이아웃 보존 DOCX, 페이지별 PDF 분할. 스캔 페이지는 OCR 시도 |
| 자르기·DPI·크기 조절 | 영역 드래그, 픽셀 크기·비율, DPI 변경 및 픽셀 재조정. JPEG DPI만 변경할 때 이미지 재압축하지 않음 |
| 논문 그림 | 이미지와 PDF를 인쇄 폭(mm)과 DPI에 맞춰 TIFF·PNG로 저장. 픽셀이 모자라면 늘리지 않고 실제 DPI로 저장하고 알림. 흰 여백 자르기, 회색조 |
| 이미지 압축 | JPEG 품질, PNG 무손실 및 JPEG·PNG 목표 용량 |
| OCR | Apple Vision 글자 인식, 언어 선택, 편집·복사·TXT 저장, 일괄 추출 |
| 이미지 병합 | 가로·세로·격자, 드래그 순서, 간격, DPI, 투명 배경 및 A/B/C 패널 |
| 이미지 ↔ PDF | 여러 이미지를 순서와 용지(이미지 크기, A4, A4+여백)를 정해 한 PDF로 저장, PDF 페이지별 이미지 저장 |
| PDF 병합·편집·압축 | 드래그 정렬, 쪽 범위(1-5, 8) 선택, 회전·삭제·선택 페이지 추출과 단축키, 무손실·균형·최소 용량 |
| 검색 가능한 PDF | 스캔한 쪽을 Apple Vision으로 읽어 보이지 않는 글자를 겹침. 쪽의 그림과 보이는 모습은 그대로이며, 이미 글자가 있는 쪽은 건너뜀. 잘못 읽은 글자가 있을 수 있음 |
| PDF 암호 | 아는 암호 해제, 새 암호 설정(AES-256). 원본은 그대로 둠 |
| 서명 추출·보관함 | 투명 배경 및 여백 자동 제거, 등록·변경·삭제 |
| PDF 서명 | 페이지 미리 보기에서 위치 이동과 모서리·크기 막대로 크기 조절. 등록 서명 선택 가능 |
| Markdown | Word·PowerPoint·Excel·한글은 기존 Windows 읽기 코드를 재사용. PDF, TXT, CSV, TSV, HTML, RTF도 지원 |
| 문서 → PDF | 설치된 LibreOffice를 사용하여 Word, PowerPoint, Excel, 한글 및 텍스트 문서를 PDF로 변환 |
| 한글 ↔ Word | HWP/HWPX ↔ DOCX. `.doc` 또는 `.docm` 입력은 LibreOffice 필요. 구형 한글은 기존 FoxDrop 읽기 코드로 복원 |
| 표 → Excel | CSV·TSV를 XLSX로 변환. 0으로 시작하는 코드와 긴 숫자·수식 문자열 보존 |

문서 PDF 변환은 [LibreOffice](https://www.libreoffice.org/download/download-libreoffice/) 설치가 필요합니다. 그 외 이미지·PDF·OCR·Markdown·DOCX/HWP 일반 변환은 별도 프로그램 없이 로컬에서 처리합니다. 한글 ↔ Word 변환 및 RTF/PDF의 Markdown 복원에서는 일부 고급 서식, 페이지 배치, 수식과 그림이 달라질 수 있습니다. 스캔 PDF는 OCR을 적용하며 읽을 수 없는 페이지는 이미지로 남겨 둡니다. GIF·여러 페이지 TIFF 입력은 첫 프레임을 사용합니다. 암호가 걸린 PDF는 "암호…"에서 먼저 해제하고, 보호된 문서는 잠금을 해제해 주세요.

## 저장 위치

설정 및 서명 보관함은 `~/Library/Application Support/Fanak/`에 저장됩니다. 설정에서 기본 DPI, 완료 알림, 단축키, 로그인 실행 여부를 지정할 수 있습니다.

## 개발 및 검증

macOS의 Python 3.12, Xcode Command Line Tools, .NET 8 SDK를 설치한 뒤 이 폴더에서 실행합니다.

```sh
python3.12 -m venv .venv
source .venv/bin/activate
python -m pip install -r requirements.txt cryptography==51.0.1 pytest==9.2.0 pyinstaller==6.22.3
bash build.sh
```

`dist/Fanak.app`과 Apple Silicon용 DMG가 생성됩니다. 빌드 도중 이미지·PDF·서명·문서·GUI 검사와 실제 Apple Vision OCR 검사, DMG의 무결성·서명 검사, DMG에서 복사한 앱의 실행 및 변환 검사를 수행합니다. LibreOffice가 설치되면 문서 PDF 검사도 실행됩니다.
