# 06. 설정 파일

- **다루는 것:** 설정 파일 위치, 값, 깨지거나 옛 형식일 때
- **다루지 않는 것:** 설정을 바꾸는 화면(명세 02 §1.5, 명세 05 §1.4)
- **근거 노션:** `VishaSTD / VishasController` (2026-11-26 02:11 판) `[vc-preference]`
- **참조 규약:** 없음

| 항목 | 내용 | 구분 | 근거 |
|---|---|---|---|
| 1 위치 | `%LOCALAPPDATA%\VishaSTD\controller\settings.json`(VishaSynapse의 `VishaSTD\server\`와 나란히). 새 위치에 파일이 없고 옛 위치(`%AppData%\VishasController\settings.json`)에 있으면 한 번 복사해 읽는다(옛 파일은 지우지 않음). 복사가 실패하면 옛 파일을 읽고, 저장은 새 위치로 한다 | 확정(대화) | `[vc-preference]`, plan_review 2026-11-26 |
| 2 값 | `ServerUrl`(명세 01 §2.1), `ShowBalloon`(빠른 설정 "알림", 기본 켬), `ShowStatusAlerts`("중요 경고", 기본 켬), `PlaySound`("알림 소리", 기본 끔). 모듈 설정은 맨 위 `"Synapse"`·`"Body"`·`"Face"` 객체 `{ "Path", "AutoActivate", "AutoRun" }`(기본 `""`, `false`, `false`). 시냅스의 `Path`는 서버 폴더(명세 05 §2.1), `AutoActivate`는 쓰지 않지만 키가 남는다. 경로는 검사하지 않고 앞뒤 공백만 지운다 | 확정(대화) | plan_review 2026-11-26, 2026-11-30 |
| 3 깨진 파일 | 읽지 못하면 기본값으로 시작한다 | 확정(대화) | plan_review 2026-11-30 |
| 4 옛 형식 | 모듈 설정이 없는 옛 파일도 기본값으로 읽는다. 없어진 키가 남아 있어도 읽기에 실패하지 않는다 | 확정(대화) | plan_review 2026-11-26 |
| 5 비밀 값 | 지금은 담을 비밀 값이 없어 `.env`를 만들지 않는다. 비밀 키가 생기면 같은 폴더의 `.env`에 둔다 | 확정(대화) | `[vc-preference]`, plan_review 2026-11-26 |
| 6 서버 주소 | 서버 주소는 이 파일에만 둔다(공개 저장소). AI는 이 파일을 읽지 않는다 | 확정(대화) | CLAUDE.md 안전 규칙 1 |

## 구현 현황

| 항목 | 상태 | 커밋 |
|---|---|---|
| 1∼6 | 구현, 화면 확인됨 2026-11-26 | b2943ea, d6126e8, a68a83a |
