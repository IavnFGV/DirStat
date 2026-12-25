"""When the agent may leave so that WSL can sleep; fake /proc, run inside Linux: python3 tests/test_agent_idle.py"""
import importlib.util
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import textwrap

agent_path = pathlib.Path(__file__).resolve().parents[1] / 'wsl' / 'agent.py'
spec = importlib.util.spec_from_file_location('disk_space_agent', agent_path)
agent = importlib.util.module_from_spec(spec)
spec.loader.exec_module(agent)


def check(condition, name):
    assert condition, name
    print('PASS', name)


def fill(directory, processes):
    """processes: {pid: (comm, ppid)} or {pid: (comm, ppid, state)}"""
    for pid, item in processes.items():
        folder = pathlib.Path(directory) / str(pid)
        folder.mkdir(exist_ok=True)
        state = item[2] if len(item) > 2 else 'S'
        (folder / 'stat').write_text(f'{pid} ({item[0]}) {state} {item[1]} 1 1 0 -1', encoding='utf-8')


def others(processes, pid=500):
    with tempfile.TemporaryDirectory() as directory:
        fill(directory, processes)
        (pathlib.Path(directory) / 'meminfo').write_text('')
        return agent.other_sessions(agent.read_processes(directory), pid)


# As seen on WSL 2.6.3 with systemd: our session plus what WSL starts by itself.
ALONE = {
    1: ('systemd', 0), 2: ('init-systemd(Ub', 1), 8: ('init', 2),
    44: ('systemd-journal', 1), 183: ('cron', 1), 384: ('systemd', 1), 387: ('(sd-pam)', 384),
    315: ('login', 2), 412: ('bash', 315),
    498: ('SessionLeader', 2), 499: ('Relay(500)', 498), 500: ('python3', 499), 501: ('du', 500),
}
TERMINAL = {312: ('SessionLeader', 2), 313: ('Relay(314)', 312), 314: ('bash', 313)}

check(others(ALONE) == [], 'system services and the login session are not users')
check(others({**ALONE, **TERMINAL}) == [312], 'a terminal open since boot is a user')
check(others({**ALONE, 600: ('SessionLeader', 2)}) == [600], 'a session that is only starting is a user')
check(others({**ALONE, 700: ('my server) S 1', 2)}) == [700], 'a program left on init is a user; brackets in its name')
check(others({**ALONE, 600: ('SessionLeader', 2, 'Z')}) == [], 'a dead session is not a user')
# Without systemd WSL's own init is process 1.
PLAIN = {1: ('init', 0), 7: ('init', 1), 498: ('SessionLeader', 1), 499: ('Relay(500)', 498), 500: ('python3', 499)}
check(others(PLAIN) == [], 'no systemd: alone')
check(others({**PLAIN, 20: ('SessionLeader', 1)}) == [20], 'no systemd: another session')
check(others({1: ('init', 0), 5: ('init', 1), 6: ('bash', 5), 500: ('python3', 6)}) is None, 'WSL 1 layout: cannot tell')
check(others({**ALONE, 499: ('Relay(500)', 77)}) is None, 'broken parent chain: cannot tell')
check(others({500: ('python3', 499), 499: ('sh', 500)}) is None, 'parent loop: cannot tell')

with tempfile.TemporaryDirectory() as directory:
    fill(directory, ALONE)
    watch = agent.IdleWatch(pid=500, proc=directory, limit=60)
    check([watch.should_leave(t, False) for t in (0, 30, 59, 60)] == [False, False, False, True], 'leaves after a minute alone')
    watch = agent.IdleWatch(pid=500, proc=directory, limit=60)
    check([watch.should_leave(t, t == 50) for t in (0, 50, 60, 119, 120)] == [False, False, False, False, True],
          'a scan starts the minute again')
    fill(directory, {600: ('SessionLeader', 2)})
    check(not watch.should_leave(500, False), 'stays with another session')
    (pathlib.Path(directory) / '600/stat').unlink()
    check(not watch.should_leave(501, False) and watch.should_leave(561, False), 'counts again after the session has ended')
    (pathlib.Path(directory) / '44/stat').write_text('garbage')
    check(not watch.should_leave(1000, False), 'unreadable /proc: stays')
    check(not agent.IdleWatch(pid=500, proc=directory + '/none').should_leave(0, False), 'no /proc: stays')

# The whole agent: exits with its own code although stdin stays open, and only with the flag.
RUNNER = '''
import os, sys, pathlib
sys.argv = ['agent.py'] + sys.argv[1:]
import importlib.util
spec = importlib.util.spec_from_file_location('agent_main', {agent!r})
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
proc = {proc!r}
folder = pathlib.Path(proc) / str(os.getpid())
folder.mkdir()
(folder / 'stat').write_text(f'{{os.getpid()}} (python3) S 499 1 1 0 -1')
real = module.IdleWatch
module.IdleWatch = lambda: real(proc=proc, limit=1)
sys.exit(module.main())
'''


def run_agent(directory, *flags, timeout):
    data, proc = pathlib.Path(directory) / 'data', pathlib.Path(directory) / 'proc'
    proc.mkdir()
    fill(proc, {pid: item for pid, item in ALONE.items() if pid != 500})
    runner = pathlib.Path(directory) / 'runner.py'
    runner.write_text(textwrap.dedent(RUNNER.format(agent=str(agent_path), proc=str(proc))))
    process = subprocess.Popen([sys.executable, str(runner), '--output', str(data / 'wsl-metrics.json'),
                                '--request', str(data / 'request.json'), '--interval', '2', '--exit-on-stdin-eof', *flags],
                               stdin=subprocess.PIPE)
    try:
        return process.wait(timeout), json.loads((data / 'wsl-metrics.json').read_text(encoding='utf-8'))
    except subprocess.TimeoutExpired:
        return None, None
    finally:
        process.stdin.close()
        process.wait(10)


with tempfile.TemporaryDirectory() as directory:
    code, metrics = run_agent(directory, '--exit-when-idle', timeout=30)
    check(code == agent.IDLE_EXIT and metrics['schemaVersion'] == 1, 'idle agent exits with its own code')
with tempfile.TemporaryDirectory() as directory:
    check(run_agent(directory, timeout=5)[0] is None, 'without the flag it stays')

print('agent idle tests passed')
