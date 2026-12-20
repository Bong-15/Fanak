# Fanak macOS 1.5.1

Mac용 Fanak입니다. Apple Silicon과 Intel Mac에서 각각 해당 CPU용 ZIP을 사용하세요. macOS 15 이상을 대상으로 빌드합니다.

## 설치 및 사용

1. GitHub Releases에서 Mac에 맞는 ZIP을 내려받아 압축을 풉니다. `Fanak.app`을 응용 프로그램 폴더로 옮깁니다.
2. Fanak을 실행하고 Finder에서 파일을 창으로 끌어오거나 파일 선택을 누릅니다. Dock의 Fanak 아이콘 위에 파일을 놓아 파일을 가져올 수도 있습니다.
3. 이미지·PDF·문서 기능 중 활성화된 기능을 선택하고 저장합니다. 원본 파일을 유지하며 결과는 원본과 같은 폴더에 새 이름으로 저장됩니다.
4. 메뉴 막대의 Fanak 아이콘으로 창을 열거나, Finder에서 파일을 끄는 도중 단축키 `⌘⇧F`(기본값)를 누르면 커서 근처의 원형 빠른 메뉴에 파일을 놓을 수 있습니다.
5. 설정 → 메뉴 호출 키 → 변경을 누른 후 원하는 키 한 개 또는 최대 세 개를 동시에 누르고 놓으면 등록됩니다. 기본값 버튼으로 복원할 수 있습니다. Esc는 등록을 취소하며 Caps Lock, Fn/Globe 등 시스템 키는 제외됩니다. 새 단축키는 설정 저장 후 적용됩니다. 전역 단축키 사용에는 macOS의 입력 모니터링 권한이 필요할 수 있습니다.

Mac용 앱은 Apple 개발자 인증서로 공증된 배포본이 아닌 경우 macOS가 첫 실행을 제한할 수 있습니다. 다운로드한 파일의 출처를 확인한 뒤 시스템 설정 → 개인정보 보호 및 보안에서 허용 여부를 결정할 수 있습니다.

## 제공 기능

| 기능 | Mac에서의 사용 |
|---|---|
| 이미지 변환 | PNG, JPG, TIFF, BMP, GIF. HEIC 또는 WebP에서 불러오기도 가능 |
| 자르기·DPI·크기 조절 | 영역 드래그, 픽셀 크기·비율, DPI 변경 및 픽셀 재조정. JPEG DPI만 변경할 때 이미지 재압축하지 않음 |
| 이미지 압축 | JPEG 품질, PNG 무손실 및 JPEG·PNG 목표 용량 |
| OCR | Apple Vision 글자 인식, 언어 선택, 편집·복사·TXT 저장, 일괄 추출 |
| 이미지 병합 | 가로·세로·격자, 드래그 순서, 간격, DPI, 투명 배경 및 A/B/C 패널 |
| 이미지 ↔ PDF | 여러 이미지를 한 PDF로 저장, PDF 페이지별 이미지 저장 |
| PDF 병합·편집·압축 | 드래그 정렬, 회전·삭제·선택 페이지 추출, 무손실·균형·최소 용량 |
| 서명 추출·보관함 | 투명 배경 및 여백 자동 제거, 등록·변경·삭제 |
| PDF 서명 | 페이지 미리 보기에서 위치 이동과 모서리·크기 막대로 크기 조절. 등록 서명 선택 가능 |
| Markdown | Word·PowerPoint·Excel·한글은 기존 Windows 읽기 코드를 재사용. PDF, TXT, CSV, TSV, HTML, RTF도 지원 |
| 문서 → PDF | 설치된 LibreOffice를 사용하여 Word, PowerPoint, Excel, 한글 및 텍스트 문서를 PDF로 변환 |
| 한글 ↔ Word | HWP/HWPX ↔ DOCX. `.doc` 또는 `.docm` 입력은 LibreOffice 필요. 구형 한글은 기존 Fanak 읽기 코드로 복원 |
| 표 → Excel | CSV·TSV를 XLSX로 변환. 0으로 시작하는 코드와 긴 숫자·수식 문자열 보존 |

문서 PDF 변환은 [LibreOffice](https://www.libreoffice.org/download/download-libreoffice/) 설치가 필요합니다. 그 외 이미지·PDF·OCR·Markdown·DOCX/HWP 일반 변환은 별도 프로그램 없이 로컬에서 처리합니다. 한글 ↔ Word 변환 및 RTF/PDF의 Markdown 복원에서는 일부 고급 서식, 페이지 배치, 수식과 그림이 달라질 수 있습니다. 스캔 PDF는 OCR을 적용하며 읽을 수 없는 페이지는 이미지로 남겨 둡니다. GIF·여러 페이지 TIFF 입력은 첫 프레임을 사용합니다. 암호화된 PDF와 보호된 문서는 잠금을 해제해 주세요.

## 저장 위치

설정 및 서명 보관함은 `~/Library/Application Support/Fanak/`에 저장됩니다. 설정에서 기본 DPI, 완료 알림, 단축키, 로그인 실행 여부를 지정할 수 있습니다.

## 개발 및 검증

macOS의 Python 3.12, Xcode Command Line Tools, .NET 8 SDK를 설치한 뒤 이 폴더에서 실행합니다.

```sh
python3.12 -m venv .venv
source .venv/bin/activate
# Intel Mac은 OpenSSL과 Rust를 설치하고 cryptography를 정적으로 빌드합니다.
if [ "$(uname -m)" = x86_64 ]; then
  brew install openssl@3 rust
  OPENSSL_STATIC=1 OPENSSL_DIR="$(brew --prefix openssl@3)" \
    python -m pip install --no-cache-dir --no-binary cryptography cryptography==51.0.1
fi
python -m pip install -r requirements.txt cryptography==51.0.1 pytest==9.2.0 pyinstaller==6.22.3
bash build.sh
```

`dist/Fanak.app`과 CPU별 ZIP이 생성됩니다. 빌드 도중 이미지·PDF·서명·문서·GUI 검사와 실제 Apple Vision OCR 검사, 패키징된 앱의 실행 및 변환 검사를 수행합니다. LibreOffice가 설치되면 문서 PDF 검사도 실행됩니다.
