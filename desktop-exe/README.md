# 우리 고장 당진 e교과서 — USB 휴대용 `.exe` 빌드 안내

이 폴더에는 웹 버전(`https://dangjin-edu.github.io/dangjin-textbook/`)의 PDF·목차·버튼/정답·QR 링크를 하나로 묶어 **인터넷 없이도 USB에서 바로 실행할 수 있는 단일 실행 파일(`우리 고장 당진 e교과서.exe`)**을 만드는 빌드 도구가 들어 있습니다.

## 주요 특징
- **단일 포터블 파일**: `.exe` 파일 하나만 USB에 복사해 실행하면 됩니다.
- **무설치·읽기 전용 USB 지원**: Windows 10/11 기본 내장 Microsoft Edge WebView2와 로컬 루프백(`127.0.0.1`) 서버를 사용하며, 임시 데이터는 PC의 `%LOCALAPPDATA%\DangjinTextbook`에만 저장하므로 USB에 파일을 쓰지 않습니다.
- **오프라인 완전 동작**: PDF.js 라이브러리와 Firebase 교과서 데이터 스냅샷(`hotspots`, `tocItems`, `activePages`)이 `.exe` 내부에 포함되어 있어 오프라인 교실에서도 버튼·정답·필기·목차가 작동합니다. (QR·외부 링크 클릭 시에만 인터넷 연결이 필요합니다.)

## 웹에서 바로 `.exe` (.zip) 내려받는 방법 (권장)
1. 웹앱(`https://dangjin-edu.github.io/dangjin-textbook/`)에서 **편집자 모드**로 로그인합니다.
2. 상단의 **EXE 출력** 버튼을 누르면 현재 PDF·버튼·목차·QR 링크가 포함된 `<교과서 제목>_USB.zip` 파일이 바로 다운로드됩니다.
3. 내려받은 `.zip` 파일의 압축을 푼 뒤, 안의 `.exe` 파일을 USB에 복사해 사용하세요.

## PowerShell로 다시 빌드하는 방법 (개발자용)
교과서 PDF(`books/dangjin.pdf`)나 클라우드(편집자 모드) 버튼·목차를 수정한 뒤 `.exe`를 새로 만들려면 저장소 루트에서 아래 명령을 실행하세요.

```powershell
powershell -ExecutionPolicy Bypass -File .\desktop-exe\build-usb-exe.ps1
```

빌드가 완료되면 `dist\우리 고장 당진 e교과서.exe` 파일이 생성됩니다.

## 학교 PC에서 SmartScreen 경고가 뜨는 경우
- 코드 서명 인증서가 없는 자체 빌드 `.exe`는 처음 실행 시 Windows SmartScreen("Windows의 PC 보호") 안내창이 나타날 수 있습니다.
- 안내창에서 **추가 정보** → **실행**을 누르면 정상 실행됩니다.
