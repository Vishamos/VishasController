# 작업 목록

## 현재 진행 (갱신: 2026-11-30 11:29)
- 진행 중: push 전 security 점검(a6d2ba6..HEAD) (Security)
- 마지막 완료: 묶음 A(Net-5 a20a5b4·559a9a6, Net-6 4c1fd04, Net-9 7afe451) 화면 확인됨
- 대기: push 대기(push 전 security 점검: Net-6 서버 문자열 표시). Proc-1 ← plan_review 보류(2단계 우선순위)
- 다음: 묶음 B(Proc-2, Proc-3, Net-7, Proc-4, Net-8, security 점검). 새 세션 권장

## 영역
Doc(문서), Spec(명세), Net(서버 접속), UI(트레이·창·알림), Mod(모듈 기능), Admin(관리 기능), Proc(프로그램 실행), Test(테스트) / 다음 번호: Doc-1, Spec-4, Net-10, UI-9, Mod-2, Admin-5, Proc-5, Test-2

## Net. 서버 접속
- [ ] Net-7 [P1] 서버 끄기(`server.shutdown`)와 자동 종료 시간(`config.get`·`config.set`)을 시냅스 ⚙️에 — 기획: 없음(사용자 요청) / 명세: 03 §4.1∼§4.4 / 이슈: VishasController-#2
- [ ] Net-8 [P1] 치지직 인증 URL 받기·검사, "치지직 연동" 버튼과 풍선 클릭으로 열기. security 대상 — 기획: 없음(사용자 요청) / 명세: 03 §6 / 이슈: VishasController-#2
- [ ] Net-1 [P2] 서버가 보낸 에러 `message`·등록 `index`를 검사 후 표시 — 기획: 없음(security 점검) / 명세: 01 §2.9, 02 §6 / 보안: UI-5 점검(보고서 파일 없음)
- [ ] Net-2 [P2] 설정 파일 읽기 실패 시 원본을 `settings.json.bak`으로 남기기 — 기획: 없음(security 점검 참고) / 명세: 01 §7.3
- [ ] Net-3 [P2] 트레이 메뉴 토글의 설정 저장 실패를 잡아 예외 종류만 표시 — 기획: 없음(security 점검) / 명세: 02 §1.2 / 보안: UI-7 점검(보고서 파일 없음)
- [ ] Net-4 [P2] 옛 위치(AppData Roaming) 설정 파일 정리 시점 정하기 — 기획: 없음(security 점검) / 명세: 02 §5.1 / 보안: UI-7 점검(보고서 파일 없음)

## UI. 트레이·창·알림
- [ ] UI-6 [P2] 전역 단축키(키 → 기능 목록), 이미 쓰는 키면 등록 실패 알림 — 기획: `[vc-window]` / 명세: 02 §3.3 (보류 대기: 프리셋 적용이 먼저)
- [ ] UI-1 [P2] UI 기술 결정(WinForms 유지 / WebView2 / WPF) — 기획: 없음(사용자 요청) (보류 대기: UI 기술)
- [ ] UI-2 [P2] 이모지 이미지 표시(지금은 `:코드:` 글자). security 대상 — 기획: 시작자료 §6 / 명세: 01 §3.3 (보류 대기: UI 기술)

## Mod. 모듈 기능
- [ ] Mod-1 [P2] ▶️/⏹️ 기능 켜기·끄기(예: 페이스 검사) — 기획: `[vc-module]` / 명세: 02 §4.2 (보류 대기: 서버 제어 메시지)

## Admin. 관리 기능 (2단계)
- [ ] Admin-1 [P2] 관리 기능 권한(localhost만 / 토큰) — 기획: 시작자료 §3-1 (보류 대기: 관리 기능 권한)
- [ ] Admin-2 [P2] 관리 기능 목록(연결 상황, 강제 종료, 서버 재시작, 치지직 재연동 등) — 기획: 시작자료 §3-2 (보류 대기: 관리 기능 목록)
- [ ] Admin-3 [P2] 상태 전달 방식(조회 / 서버 알림) — 기획: 시작자료 §3-3 (보류 대기: 상태 전달 방식)
- [ ] Admin-4 [P2] 서버 에러를 컨트롤러로 받아 표시 — 기획: 시작자료 §3-4 (보류 대기: 서버 에러 받기)

## Proc. 프로그램 실행
- [ ] Proc-2 [P1] 시냅스 ⏻로 서버 실행(서버 폴더, `node VishaCore.js` 고정, 자동 실행, 줄 글자). security 대상 — 기획: `[vc-simple_module]` / 명세: 03 §2 / 이슈: VishasController-#2
- [ ] Proc-3 [P1] 서버 종료 코드 처리와 자동 재시작 한도(5분 3번), 중요 경고 — 기획: 없음(사용자 요청) / 명세: 03 §3 / 이슈: VishasController-#2
- [ ] Proc-4 [P1] 시냅스 ⚙️에 "서버 폴더 열기"·"치지직 Client Secret 입력" 버튼. security 대상 — 기획: 없음(사용자 요청) / 명세: 03 §4.5∼§4.6 / 이슈: VishasController-#2
- [ ] Proc-1 [P2] ⏻ 실행(설정 경로로 실행, 실행 중이면 비활성, 자동 실행). security 대상 — 기획: `[vc-module]` / 명세: 02 §4.1 (보류 대기: ⏻ 실행)

## Test. 테스트
- [ ] Test-1 [P2] 테스트 프로젝트 `tests/VishasController.Tests` 추가와 `MessageParser` 경계값 테스트(NuGet 승인 필요) — 기획: 없음(AI 발견) / 명세: 01 (보류 대기: 테스트 프로젝트 도입 시점)

## 올린 이슈
- 없음
