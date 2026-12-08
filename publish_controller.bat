@echo off
rem VishasController 배포 파일 만들기: publish\VishasController.exe(런타임 포함, 받는 PC에 아무것도 필요 없음)를 만든다.
rem 환경 변수 VISHAS_CONTROLLER_BUILD_DIR이 있으면 그 폴더 바로 아래에도 복사한다.
rem 복사 위치는 PC마다 다르고 공개 저장소에 적지 않으므로 환경 변수로만 받는다.
rem 인자 nopause: 끝에 멈추지 않는다(Claude가 실행할 때). 더블클릭 실행은 그대로 멈춘다.
chcp 65001 >nul
cd /d "%~dp0"
set "NOPAUSE="
if /i "%~1"=="nopause" set "NOPAUSE=1"
set "PROJ=src\VishasController\VishasController.csproj"

echo 배포 파일 만드는 중...
dotnet publish "%PROJ%" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish -v q -nologo
if errorlevel 1 goto fail

echo 만들었습니다: publish\VishasController.exe

if not defined VISHAS_CONTROLLER_BUILD_DIR (
    echo 환경 변수 VISHAS_CONTROLLER_BUILD_DIR이 없어 복사는 건너뜁니다.
    goto done
)

echo 복사 중: VISHAS_CONTROLLER_BUILD_DIR 폴더
if not exist "%VISHAS_CONTROLLER_BUILD_DIR%\" mkdir "%VISHAS_CONTROLLER_BUILD_DIR%"
call :copyretry
if errorlevel 1 goto copynew
rem 전에 옆에 둔 새 파일이 있으면 이제 필요 없다.
del "%VISHAS_CONTROLLER_BUILD_DIR%\VishasController_new.exe" >nul 2>nul
echo 복사했습니다.
goto done

rem 앱이 켜져 있으면 덮을 수 없으므로 옆에 두고, 앱이 다음에 시작할 때 교체한다(SelfUpdate.cs).
rem 복사 도중의 파일을 앱이 켜지 않게 다른 이름으로 복사한 뒤 이름을 바꾼다.
:copynew
copy /y "publish\VishasController.exe" "%VISHAS_CONTROLLER_BUILD_DIR%\VishasController_new.tmp" >nul 2>nul
if errorlevel 1 goto copyfail
move /y "%VISHAS_CONTROLLER_BUILD_DIR%\VishasController_new.tmp" "%VISHAS_CONTROLLER_BUILD_DIR%\VishasController_new.exe" >nul 2>nul
if errorlevel 1 goto copyfail
echo 앱이 켜져 있어 VishasController_new.exe로 두었습니다. 앱을 껐다 켜면 새 버전으로 바뀝니다.
goto done

rem 방금 만든 exe를 백신이 몇 초 검사하며 잠그는 일이 있어, 실패하면 2초 쉬고 최대 3번 시도한다.
rem 대기는 ping으로 한다(timeout은 입력이 연결되지 않은 실행에서 오류가 남).
:copyretry
for /l %%i in (1,1,3) do (
    copy /y "publish\VishasController.exe" "%VISHAS_CONTROLLER_BUILD_DIR%\" >nul 2>nul && exit /b 0
    echo   복사 재시도 %%i/3...
    ping -n 3 127.0.0.1 >nul
)
exit /b 1

:copyfail
echo 복사 실패. 폴더에 접근할 수 있는지, 받는 쪽에서 앱이 실행 중이지 않은지 확인하세요.
if not defined NOPAUSE pause
exit /b 1

:fail
echo 빌드 실패. 위 메시지를 확인하세요.
if not defined NOPAUSE pause
exit /b 1

:done
if not defined NOPAUSE pause
exit /b 0
