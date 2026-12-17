"""Render held-out synthetic rollouts and results from the RuntimeCheck console."""
from pathlib import Path
import sys
import subprocess
from functools import lru_cache

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from navigator.env import NavEnv, FollowerPolicy
from navigator.physics import ACTIONS

BG = '#091323'
FG = '#f1f6ff'
MINT = '#59ebcd'
AMBER = '#ffd174'
DIM = '#a0b7d0'


@lru_cache(None)
def font(size):
    return ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', size, index=1)


def canvas(title):
    image = Image.new('RGB', (1280, 720), BG)
    d = ImageDraw.Draw(image)
    d.text((48, 21), 'CU   /   NEURAL     +     LOCAL TEST     0.1.0-alpha', MINT, font(20))
    d.text((1232, 23), '합성 테스트   ·   실제 게임 화면 아님', AMBER, font(20), anchor='ra')
    d.text((48, 62), title, FG, font(34))
    return image, d


def simulation(seed, index):
    env = NavEnv(split='eval', seed=777, pool_size=64)
    obs, _ = env.reset(seed=seed)
    controller = FollowerPolicy(env)
    base, d = canvas(f'0{index}    목적지 이동     /     규칙 기반 제어')
    g = env.grid
    scale = 18

    def pos(x, y):
        return (64 + scale*x, 553 - scale*y)

    d.text((1230, 78), f'LEVEL   {env.seed_id}     /     SEED   {seed}', DIM, font(19), anchor='ra')
    for y in range(23):
        for x in range(g.width):
            u, v = pos(x, y)
            if g.is_solid(x, y):
                d.rectangle((u, v-scale, u+17, v-1), '#223a53')
                if not g.is_solid(x, y+1):
                    d.line((u, v-scale, u+17, v-scale), '#7c9cbb', width=2)
            elif g.is_climbable(x, y):
                d.rectangle((u+6, v-18, u+11, v-1), '#8a77cf')
            if g.hazard_at(x, y):
                d.rectangle((u, v-12, u+17, v-1), '#ff646c')
    gx, gy = pos(env.goal[0]*0.5, env.goal[1])
    d.line((gx, gy, gx, gy-49), AMBER, width=3)
    d.polygon([(gx, gy-49), (gx+26, gy-40), (gx, gy-31)], AMBER)
    d.text((gx, gy-83), '목표', AMBER, font(18), anchor='ma')
    track = [pos(env.s.x, env.s.y)]
    while True:
        action = controller.act(obs)
        obs, _, term, trunc, info = env.step(action)
        track.append(pos(env.s.x, env.s.y))
        if env.t % 2 and not (term or trunc):
            continue
        image = base.copy()
        d = ImageDraw.Draw(image)
        d.line(track, MINT, width=3)
        x, y = track[-1]
        d.rounded_rectangle((x-8, y-26, x+8, y), 5, MINT)
        d.ellipse((x-7, y-41, x+7, y-27), FG)
        k = ACTIONS[action]
        keys = ' + '.join(n for n in ('left','right','up','down','jump') if getattr(k,n)) or 'idle'
        done = term or trunc
        values = [('상태', '도착' if done and info['success'] else '이동 중'),
                  ('경과 시간', f'{env.t*env.body.dt:.2f} s'), ('이동 입력', keys.upper()),
                  ('입력 변경', str(env.stats['inputs'])), ('점프', str(env.stats['jumps']))]
        for left, (key, val) in zip((60,270,500,855,1080), values):
            d.text((left, 583), key, DIM, font(19))
            d.text((left, 615), val, MINT if left == 60 else FG, font(26))
        d.rectangle((60, 684, 1220, 688), '#233950')
        d.rectangle((60, 684, 60+1160*(1 if done else min(.98, env.t / env.limit)), 688), MINT)
        yield image
        if done:
            assert info['success']
            yield from [image]*30
            break


def frames(log):
    for i, seed in enumerate((779, 783, 847), 1):
        yield from simulation(seed, i)
    checks = [line[5:] for line in Path(log).read_text().splitlines() if line.startswith('PASS ')]
    labels = [('survival preempts whole route', '낙하 구조 우선   /   이동과 점프 취소'),
              ('focus release', '창 포커스 상실   /   가상 입력 해제'),
              ('no resume', '포커스 복귀   /   자동 이동 재개 방지'),
              ('manual takeover', '물리 키 입력   /   수동 제어 우선'),
              ('latched stop', '긴급 정지   /   정지 상태 유지'),
              ('no duplicate events', '로그 감시   /   중복 이벤트 방지')]
    for i in range(1, len(labels)+1):
        image, d = canvas('04    공유 런타임     /     C# 자동 테스트 결과')
        for j, (name, label) in enumerate(labels[:i]):
            assert name in checks
            y = 163+j*78
            d.rounded_rectangle((50,y,1230,y+62), 9, '#15283e')
            d.text((75,y+8), label, FG, font(26))
            d.text((1120,y+8), 'PASS', MINT, font(25))
        yield from [image]*(18 if i < len(labels) else 70)


if __name__ == '__main__':
    writer = subprocess.Popen(['ffmpeg','-loglevel','error','-y','-f','rawvideo','-pix_fmt','rgb24',
        '-s','1280x720','-r','25','-i','-','-c:v','libx264','-crf','18','-pix_fmt','yuv420p',
        '-movflags','+faststart',sys.argv[2]], stdin=subprocess.PIPE)
    try:
        for frame in frames(sys.argv[1]):
            writer.stdin.write(frame.tobytes())
    finally:
        writer.stdin.close()
        if writer.wait():
            raise RuntimeError('video encoder failed')
