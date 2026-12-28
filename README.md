# FoxDrop 개발 문서

예전 이름은 Fanak입니다. Windows 1.7.1부터 화면에 보이는 이름을 FoxDrop으로 바꿨고(macOS는 다음 버전에서 바뀝니다), 실행 파일·배포 파일·설정 폴더·저장소 이름은 기존 사용자의 자동 업데이트가 이어지도록 그대로 둡니다.

탐색기에서 파일을 끌다가 키 하나를 누르면 원형 메뉴가 열리고, 이미지·PDF 변환, 이미지 크기 조절·압축·OCR·병합, PDF 병합·편집·압축, 이미지 자르기, DPI 변경, 서명 배경 제거·PDF 삽입, 문서 Markdown 변환을 할 수 있는 Windows 앱입니다.

**[Windows 최신 버전 내려받기](https://github.com/Bong-15/Fanak/releases/latest)** ZIP을 풀어 `Fanak.exe`를 실행하면 됩니다. 사용법은 그 안의 `사용설명서.txt`에 있습니다.

**[macOS 버전 내려받기](https://github.com/Bong-15/Fanak/releases/tag/261228-macos-ver1.7.1)** Apple Silicon(M 시리즈)용 DMG 설치 파일을 제공합니다. 설치 방법과 기능은 [macOS 사용설명서](macos/README.md)를 참고하세요.

현재 버전은 **Windows 및 macOS 1.7.1**입니다. 1.7에서 논문 그림 내보내기, PDF 암호 해제·설정, 스캔 PDF의 글자 인식(검색 가능한 PDF), 이미지→PDF 순서·용지 지정, 파일 선택 작업 창, 실패 항목 다시 시도를 추가했습니다. PDF의 내부 그래픽 객체에 있는 본문과 겹쳐진 워터마크 계층을 분리하고, 다단 읽기 순서를 복원합니다. 가로 괘선 표를 인식하며 셀 배치가 불확실한 복잡한 표는 원본 이미지로 보존합니다. Windows 1.6.3에서 추가된 동기화 폴더 로컬 설치 전환과 기존 자동 업데이트를 지원합니다.

설정에서 자동 업데이트 확인 여부를 변경하거나 메뉴에서 직접 확인할 수 있습니다. 업데이트를 승인하면 공식 GitHub 배포 파일의 크기, SHA-256 및 앱 버전을 검증하고 기존 설정과 서명을 유지하며 교체합니다. 처음에는 1.6.1 배포본을 직접 설치해야 합니다. Windows에서는 폴더 전체를 풀어 쓰기 가능한 위치에, macOS에서는 Fanak.app을 응용 프로그램 폴더에 설치하세요.

## 빌드

Windows에 포함된 C# 컴파일러 및 Python 3.12 환경을 사용합니다. 첫 빌드에서 QPDF 공식 배포본과 AI 모델을 내려받고 SHA256 체크섬을 확인합니다. 결과는 `dist/Fanak`에 만들어지며, 이 폴더 전체를 배포하면 됩니다.

```bash
python -m pip install -r macos/requirements.txt pyinstaller==6.22.3
powershell -ExecutionPolicy Bypass -File build.ps1
```

## 코드 구성

- `src/MouseWatcher.cs`: 전역 마우스 훅으로 호출 키를 누른 드래그를 감지합니다. 창이 바빠도 포인터가 끊기지 않게 전용 스레드에서 돕니다.
- `src/RadialWindow.cs`: 원형 메뉴이자 드롭 대상입니다.
- `src/Actions.cs`: 메뉴 항목의 이름·설명·묶음과 원형 메뉴에 올릴 항목, 탐색기와 같은 파일 이름 정렬입니다.
- `src/ActionWindow.cs`: 모든 작업을 단추로 보여 주는 창입니다. 트레이의 "파일 선택하여 변환…"과 원형 메뉴의 "더 보기…"가 엽니다.
- `src/FigureExport.cs`, `src/FigureWindow.cs`: 인쇄 폭과 DPI에 맞춘 논문 그림 저장입니다. 픽셀을 늘리지 않고 실제 DPI를 기록합니다.
- `src/ImagePdfWindow.cs`, `src/PdfPasswordWindow.cs`: 이미지→PDF의 순서·용지 창과 PDF 암호 창입니다.
- `src/SearchablePdf.cs`, `src/SearchablePdfWindow.cs`: 스캔한 쪽을 Windows OCR로 읽어 보이지 않는 글자층을 넣습니다. 쪽의 그림은 다시 압축하지 않습니다.
- `src/EditWindows.cs`: 자르기 창, DPI 창, 창 공통 도구입니다.
- `src/StatusWindow.cs`: 화면 구석의 진행·완료·실패 카드입니다.
- `src/SettingsWindow.cs`: 설정 창(일반, 사용법, 정보 탭)입니다.
- `src/Settings.cs`: 설정 저장, 자동 실행, 호출 키 이름을 맡습니다.
- `src/Theme.cs`: 모든 창이 함께 쓰는 스타일입니다.
- `src/Converter.cs`: 지원 형식 판단, 변환, DPI 확인, JPG DPI 수정을 맡습니다. 이미지는 WIC, PDF 읽기는 Windows.Data.Pdf를 쓰고, PDF 쓰기는 직접 구현했습니다.
- `src/ImageProcessing.cs`: 픽셀 크기 조절, JPEG·PNG 압축, 가로·세로·격자 이미지 병합을 처리합니다.
- `src/ImageOcr.cs`: Windows에 설치된 OCR 언어로 이미지의 글자를 추출합니다.
- `src/ImageToolWindows.cs`, `src/ImageMergeWindow.cs`: 이미지 도구 선택, 크기·압축·OCR 설정, 병합 순서와 배치를 지정하는 창입니다.
- `src/PdfMergeWindow.cs`: 드래그 또는 위·아래 버튼으로 PDF 병합 순서를 지정하는 창입니다.
- `src/PdfPageWindow.cs`, `src/PdfCompressWindow.cs`: PDF 페이지 편집과 압축 설정 창입니다.
- `src/ReorderListBox.cs`: PDF 병합, 페이지 편집 및 이미지 병합 목록의 드래그 순서 변경입니다.
- `src/PdfOperations.cs`: 배포본에 들어 있는 [QPDF](https://github.com/qpdf/qpdf)를 실행해 PDF 페이지를 병합·편집·압축합니다.
- `src/SignatureWindow.cs`, `src/SignatureImage.cs`: 서명 사진의 종이 배경을 투명하게 만들고 여백을 자동으로 자르는 창과 이미지 처리입니다.
- `src/PdfSignWindow.cs`, `src/PdfSignature.cs`: PDF 페이지에서 서명 위치와 크기를 지정하고 투명 이미지 객체를 삽입합니다.
- `src/SignatureLibrary.cs`, `src/SignatureLibraryPanel.cs`: 자주 사용하는 서명 이미지를 현재 Windows 계정에 등록하고 관리합니다.
- `src/Markdown.cs`: MD 변환의 입구와 공통 출력(서식, 표, 각주, 그림 폴더)입니다.
- `src/OfficeReaders.cs`: `.docx`, `.pptx`, `.xlsx`, `.hwpx`를 읽습니다. 모두 XML을 담은 zip이라 해당 프로그램이 필요 없습니다.
- `src/HwpReader.cs`: 나머지 한글 형식을 읽습니다. 확장자가 아니라 파일 첫 바이트로 HWP 5.0(`.hwp`, `.hwt`), HWP 3.x, HWPML(`.hml`, `.hwpml`), zip(`.hwpx`, `.hwtx`, `.owpml`)을 가립니다.
- `src/Hwp3Codes.cs`: HWP 3.x의 특수 기호 코드표입니다. 한글로 KS X 1001 전체를 저장한 파일에서 읽어 낸 값입니다.
- `src/TextDocs.cs`: `.txt`, `.csv`, `.tsv`, `.html`, `.rtf`를 읽고, CSV를 `.xlsx`로 씁니다. 인코딩(UTF-8/CP949)을 판별하고, Word에 넘길 HTML에서 외부 연결을 지웁니다.
- `src/OfficePdf.cs`: 설치된 Word, PowerPoint, Excel, 한글을 창 없이 띄워 PDF로 내보내고, 한글로 DOCX·HWP 변환을 합니다. 앱에서 유일하게 Windows 외의 프로그램이 필요한 기능이라, 없는 PC에서는 메뉴에 나오지 않습니다.
- `src/PdfText.cs`: PDF 구조를 직접 읽어 글자, 선, 그림의 위치를 뽑습니다. Windows.Data.Pdf는 페이지를 그리기만 하고 글자를 주지 않기 때문입니다.
- `src/PdfToMd.cs`: 그 위치로 줄, 단, 표, 문단, 제목을 복원합니다. 글자를 읽을 수 없는 쪽은 Windows.Media.Ocr로 읽습니다.
- `src/Program.cs`: 진입점, 트레이 아이콘, 변환 대기열, 명령줄 모드가 있습니다.
- `src/AssemblyInfo.cs`: 파일 속성에 보이는 제품 이름과 버전입니다.
- `tools/MakeIcon.ps1`: 사막여우 아이콘을 그려 `src/Fanak.ico`를 만듭니다. 그림을 바꿀 때만 실행합니다.
- `package/`: 빌드할 때 배포 폴더로 복사되는 파일입니다.

## 저장 위치

- **설정:** `Fanak.exe` 옆의 `settings.ini`. 폴더에 쓸 수 없으면 `%LOCALAPPDATA%\Fanak\settings.ini`.
- **변환 기록:** `%LOCALAPPDATA%\Fanak\fanak.log`. 파일 경로가 담기므로 일부러 배포 폴더 밖에 둡니다. 1MB를 넘으면 새로 시작합니다.
- **등록된 서명:** `%LOCALAPPDATA%\Fanak\Signatures`의 이름별 PNG 파일입니다. 앱 업데이트와 별도로 유지되며 현재 Windows 계정에서 관리합니다.
- **자동 실행:** `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`의 `FanakConvert`. 켰을 때만 만들어집니다.

## DPI 처리

- 저장한 뒤 파일을 다시 읽어 값을 비교합니다. 다르면 결과를 지우고 실패로 알립니다.
- JPG를 JPG로 저장하면서 DPI만 바꿀 때는 다시 압축하지 않고 JFIF와 EXIF의 해상도 값만 수정합니다.
- 다른 경우에는 새 DPI로 인코딩합니다. PNG, TIFF, BMP는 무손실이라 픽셀이 그대로입니다.
- 포토샵 전용 해상도 정보(APP13)와 XMP는 수정하지 않습니다. 포토샵에서 만든 JPG를 포토샵에서 열면 예전 값이 보일 수 있습니다.

## 명령줄 모드

```bash
Fanak.exe --convert PNG --dpi 300 --resample --crop 0,0,100,100 파일
```

`--dpi`, `--resample`, `--crop`은 선택 사항이고, 형식 자리에 `ORIGINAL`을 쓰면 원본 형식을 유지합니다. 문서를 Markdown으로 바꿀 때는 형식 자리에 `MD`를 씁니다. 실행 중인 앱은 `Fanak.exe --quit`로 끌 수 있습니다.

PDF 병합은 지정한 파일 순서대로 실행합니다.

```bash
Fanak.exe --convert MERGE 01.pdf 02.pdf
```

PDF 페이지 편집, 압축, 서명 배경 제거를 명령줄에서도 실행할 수 있습니다. 페이지 번호는 1부터 시작하고 `:` 뒤 숫자는 원본에서 추가할 회전 각도(0, 90, 180, 270)입니다. `--extract`를 붙이면 선택 페이지 추출 파일이 됩니다. 압축 옵션은 `Lossless`, `Balanced`, `Small`입니다.

```bash
Fanak.exe --convert PDFEDIT --pages 3:90,1,2 input.pdf
Fanak.exe --convert PDFEDIT --pages 1,3 --extract input.pdf
Fanak.exe --convert COMPRESS --compression Lossless input.pdf
Fanak.exe --convert SIGNATURE --threshold 220 signature.jpg
```

서명 추출은 기본적으로 바깥쪽 투명 여백을 자동으로 자릅니다. `--keep-canvas`를 붙이면 원본 픽셀 크기를 유지합니다.

PDF에 서명 이미지를 삽입할 때는 `--placement` 뒤에 페이지 번호와 화면 왼쪽·위쪽부터의 위치, 너비, 높이를 0~1의 비율로 지정합니다. 여러 페이지에 넣을 때는 `--placement`를 반복합니다.

```bash
Fanak.exe --convert PDFSIGN --signature signature.png --placement 1,0.65,0.8,0.2,0.08 input.pdf
```

이미지 도구는 아래처럼 실행할 수 있습니다. 크기 조절은 원본 비율을 유지하며 `--stretch`를 붙이면 지정한 가로·세로 픽셀로 맞춥니다. 압축은 JPEG 품질 또는 목표 용량(KB)을 지정하며, 목표 용량에 맞추기 위해 해상도가 줄어들 수 있습니다. OCR은 설치된 Windows OCR 언어를 사용합니다. 병합은 지정한 입력 순서로 진행합니다.

```bash
Fanak.exe --convert RESIZE --size 1200,800 --output-format PNG input.jpg
Fanak.exe --convert IMGCOMPRESS --quality 85 --output-format JPG input.png
Fanak.exe --convert IMGCOMPRESS --target-kb 200 --output-format PNG input.png
Fanak.exe --convert OCR --ocr-language ko input.png
Fanak.exe --convert IMGMERGE --layout Grid --columns 2 --gap 10 --image-dpi 300 --labels --transparent --output-format PNG a.png b.png c.png
```

논문 그림, A4 PDF, PDF 암호, 검색 가능한 PDF는 아래처럼 실행합니다. 암호는 프로세스 목록에 남지 않도록 표준 입력(UTF-8)으로 받습니다.

```bash
Fanak.exe --convert FIGURE --figure-width 174 --dpi 300 --output-format TIFF --gray --no-trim figure.pdf
Fanak.exe --convert PDF --a4 15 a.png b.png
echo mypassword| Fanak.exe --convert PDFPASSWORD --password-stdin input.pdf
echo mypassword| Fanak.exe --convert PDFPASSWORD --set-password --password-stdin input.pdf
Fanak.exe --convert PDFOCR --ocr-language ko scan.pdf
```

## 알려진 제한

사용자용 제한 사항은 [package/사용설명서.txt](package/사용설명서.txt)에 있습니다. 코드 서명이 없어서 인터넷으로 받은 경우 Windows의 PC 보호 경고가 뜰 수 있습니다.
