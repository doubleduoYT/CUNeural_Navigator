# Windows 실게임 검증 절차 (아직 미실시)

1. Windows x64에서 본인 소유 C:U 1.0.1의 별도 테스트 설치본과 BepInEx 5.4 x64를 준비한다. 다른 모드는 제외하고 한 번 실행 후 종료한다. 게임 파일을 업로드하지 않는다.
2. WSL Ubuntu에 mono-mcs, python3를 설치한다. 저장소 루트에서 아래 명령을 실행한다. 경로는 실제 설치 위치로 바꾼다. 기존 빌드 보관이 필요하면 build/package를 먼저 백업한다.

   ```bash
   git rev-parse HEAD
   GAME_DIR='/mnt/c/Games/Casualties Unknown' bash scripts/package.sh
   ```

3. 생성된 build/CUNeuralNavigator-0.1.0.zip의 CUNeuralNavigator 폴더만 BepInEx/plugins 아래에 푼다. 중복 DLL은 제거한다. Windows에서 CUNAV_TRIALS, CUNAV_LEARNED 환경 변수를 해제한다. BepInEx/config/org.cuneural.navigator.cfg에서 WriteTrials=true, UseLearnedPolicy=false, Risk=0으로 설정한다. 최초 실행 후 설정 파일이 생성되면 게임을 종료하고 수정한다.
4. 오프라인 싱글 플레이에서 BepInEx/LogOutput.log의 virtual input installed in 2 game input methods를 확인한다. 패치 오류나 TEST MODE가 보이면 중단한다.

각 항목을 창 모드 1280×720과 전체 화면 1920×1080에서 3회씩 반복한다. 실패하면 즉시 수동 입력으로 정지하고 지속 시 게임을 종료한다.

| 조작 | 판정 기준 |
|---|---|
| 우측 상단 버튼과 설정을 누르고 경로 표시를 전환 | 버튼과 패널이 겹치지 않고 공격이나 이동이 발생하지 않는다. targeting=True를 확인한다. |
| 선택 중 게임 UI를 클릭한 뒤 평지의 먼 지점을 클릭하고 잠시 누른다 | UI 클릭에는 목표가 생기지 않는다. 지면 클릭 한 번에 pick screen과 world가 한 번 기록되고 공격하지 않는다. 카메라 이동 중 표식이 같은 지면에 남고 도착하면 정지한다. |
| 도달할 수 없는 지점을 선택한 뒤 재선택 | 빨간 표식과 이동 불가 메시지가 보인다. 재선택 시 이전 표식이 사라진다. |
| 선택 중 Esc, 우클릭, 이동 키, Alt+Tab을 각각 시도 | 선택이 취소된다. 복귀 후 재선택 없이 이동을 시작하지 않는다. |
| 이동 중 ✕, 실제 방향 키, 점프, 일시정지, 메뉴, Alt+Tab을 각각 시도 | 가상 입력과 목표 표식이 해제된다. 물리 키는 동작하고 복귀 후 자동 재개하지 않는다. navigation end의 reason과 keys=False를 확인한다. 포커스 상실 시 focus=False도 확인한다. |
| 취소 후 다시 선택하고 정상 이동 | 이전 이동이나 클릭이 반복되지 않는다. 선택 모드 밖에서 일반 입력이 복구된다. |

별도 관찰 항목은 사다리·밧줄 진입과 이탈, 얕은 물 탈출, 이동 위험물 회피, 다리 부상 시 점프 제한이다. 안전한 테스트 저장본에서만 시도한다. 지형과 신체 상태, 계획 경로와 실제 착지 차이를 기록한다. 관찰하지 못하면 미검증으로 둔다.

커밋, ZIP SHA256, 게임과 BepInEx 버전, 화면 설정, 시각, 조작, 기대값, 실제 결과, 재현 횟수와 해당 LogOutput.log 및 BepInEx/CUNeuralNavigator_trials.csv 행을 로컬에 보관한다. 선택 단계 취소는 로그에만 남는다. 개인정보와 게임 자료는 공유하지 않는다. 테스트 종료 후 게임을 닫고 플러그인 폴더를 제거하여 원복한다.
