"""Compare pinned commit identities and exact compiled dependency file hashes."""
from pathlib import Path
import argparse,hashlib,json

def commit(path):
    git=path/'.git'
    if git.is_file():git=(path/git.read_text().strip().split(': ',1)[1]).resolve()
    head=(git/'HEAD').read_text().strip()
    if not head.startswith('ref: '):return head
    ref=head[5:];target=git/ref
    if target.exists():return target.read_text().strip()
    for row in (git/'packed-refs').read_text().splitlines():
        if row.endswith(' '+ref):return row.split()[0]
    raise ValueError('Cannot resolve dependency HEAD')

def main():
    p=argparse.ArgumentParser();p.add_argument('--sdk',type=Path,required=True);p.add_argument('--tinyusb',type=Path,required=True);args=p.parse_args()
    lock=json.loads((Path(__file__).resolve().parents[1]/'vendor/dependencies-lock.json').read_text())
    for component in lock['components']:
        root=args.tinyusb if component['root']=='tinyusb' else Path(__file__).resolve().parents[1]/component['root'][6:] if component['root'].startswith('local:') else args.sdk/component['root']
        assert component.get('local_patch') or commit(root)==component['commit'],f"Commit drift: {component['name']}"
        for item in component['files']:
            assert hashlib.sha256((root/item['path']).read_bytes()).hexdigest()==item['sha256'],f"File drift: {component['name']}/{item['path']}"
    print('PASS: locked SDK/lwIP/CYW43/blob/TinyUSB/cJSON hashes and licenses')

if __name__=='__main__':main()
