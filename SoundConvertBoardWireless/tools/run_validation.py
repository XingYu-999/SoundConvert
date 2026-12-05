"""Reproducible offline validation; no serial, physical flash or audio devices."""
from pathlib import Path
import argparse,datetime,hashlib,json,os,shutil,subprocess,sys,time,xml.etree.ElementTree as ET

BOARD=Path(__file__).resolve().parents[1]
ROOT=BOARD.parent

def main():
    p=argparse.ArgumentParser();mode=p.add_mutually_exclusive_group(required=True);mode.add_argument('--offline',action='store_true');mode.add_argument('--hil',action='store_true');args=p.parse_args()
    stamp=datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ')
    output=BOARD/'artifacts/wireless'/stamp;output.mkdir(parents=True)
    report={'started_at_utc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'scope':'Offline software/build checks only; no physical board, serial, flash or audio acceptance','release_ready':False,'run_directory':str(output),'checks':[]}
    latest=BOARD/'TODO/implementation-validation.json'
    latest.write_text(json.dumps({**report,'status':'RUNNING'},indent=2),encoding='utf-8')
    def run(name,command):
        log=output/(name+'.log');began=time.monotonic();start=datetime.datetime.now(datetime.timezone.utc).isoformat()
        print('RUN '+name,flush=True)
        try:
            with log.open('w',encoding='utf-8') as stream:
                result=subprocess.run([str(x) for x in command],cwd=ROOT,stdout=stream,stderr=subprocess.STDOUT,env={**os.environ,'DOTNET_CLI_TELEMETRY_OPTOUT':'1'})
            status='PASS' if result.returncode==0 else 'FAIL';code=result.returncode
        except Exception as exc:
            log.write_text(str(exc),encoding='utf-8');status='FAIL';code=-1
        report['checks'].append({'id':name,'status':status,'exit_code':code,'started_at_utc':start,'duration_seconds':round(time.monotonic()-began,3),'log':str(log)})
        print(status+' '+name,flush=True)
        return status=='PASS'
    if args.offline:
        shell=shutil.which('pwsh') or shutil.which('powershell')
        build=BOARD/'tools/Build-Wireless.ps1'
        run('L1-L2-wireless-build-host',[shell,'-NoProfile','-File',build,'-Python',sys.executable,'-HostChecks'])
        run('L2-usb-only-build',[shell,'-NoProfile','-File',build,'-Python',sys.executable,'-UsbOnly'])
        user=Path(os.environ['USERPROFILE']);sdk=user/'.pico-sdk/sdk/2.3.1'
        run('L2-wired-reference-configure',['cmake','-S',ROOT/'SoundConvertBoard','-B',BOARD/'build-wired-reference','-G','Ninja','-DCMAKE_MAKE_PROGRAM='+str(user/'.pico-sdk/ninja/v1.13.2/ninja.exe'),'-DPICO_SDK_PATH='+str(sdk),'-DPICO_TOOLCHAIN_PATH='+str(user/'.pico-sdk/toolchain/15_2_Rel1'),'-DCMAKE_BUILD_TYPE=Release'])
        run('L2-wired-reference-build',['cmake','--build',BOARD/'build-wired-reference','--parallel','8'])
        run('B02-uf2-negative-tests',[sys.executable,BOARD/'tests/test_artifacts.py'])
        run('L2-client-build',['dotnet','build',ROOT/'SoundConvertClient/UsbAudioBridge.slnx','-c','Release','-m:1','-nodeReuse:false','-p:UseSharedCompilation=false','-p:NuGetAudit=false'])
        run('L1-L3-client-regression',['dotnet','run','--project',ROOT/'SoundConvertClient/Checks','-c','Release','--no-build'])
        run('OTA-desktop-transfer',['dotnet','run','--project',ROOT/'SoundConvertClient/Checks','-c','Release','--no-build','--','--lan-firmware',BOARD/'build-wireless/SoundConvertBoardWireless.scfw'])
        run('W01-window-layout',['dotnet','run','--project',ROOT/'SoundConvertClient/WindowChecks','-c','Release','--no-build','--',output/'ui','--provisioning'])
        run('L0-document-archive',[sys.executable,BOARD/'TODO/validate_delivery.py'])
        baseline=json.loads((BOARD/'TODO/baseline-manifest.json').read_text(encoding='utf-8'))
        wired=[row for row in baseline['files'] if row['file'].startswith('SoundConvertBoard/')]
        unchanged=all(hashlib.sha256((ROOT/row['file']).read_bytes()).hexdigest()==row['sha256'] for row in wired)
        report['checks'].append({'id':'B00-wired-sources-unchanged','status':'PASS' if unchanged else 'FAIL','files':len(wired)})
        files=[]
        for directory in [BOARD,ROOT/'SoundConvertClient/Core/Provisioning',ROOT/'SoundConvertClient/Runtime/Provisioning',ROOT/'SoundConvertClient/ProvisioningCli']:
            for path in directory.rglob('*'):
                rel=path.relative_to(directory)
                if any(part.startswith('build') or part in ('artifacts','vendor','.git','bin','obj','TODO') for part in rel.parts):continue
                if path.is_file() and (path.suffix in ('.c','.h','.py','.ps1','.cs','.csproj','.ld') or path.name=='CMakeLists.txt'):files.append(path)
        for name in ['SoundConvertClient/App/MainWindow.axaml','SoundConvertClient/App/MainWindow.axaml.cs','SoundConvertClient/App/Views/UsbProvisioningWindow.axaml','SoundConvertClient/App/Views/UsbProvisioningWindow.axaml.cs','SoundConvertClient/Core/FirmwareUf2.cs','SoundConvertClient/Checks/ProvisioningChecks.cs','SoundConvertClient/WindowChecks/Program.cs']:
            files.append(ROOT/name)
        report['source_files']=[{'file':str(path.relative_to(ROOT)).replace('\\','/'),'sha256':hashlib.sha256(path.read_bytes()).hexdigest()} for path in sorted(set(files))]
        report['firmware']=json.loads((BOARD/'build-wireless/firmware-validation.json').read_text(encoding='utf-8'))
        report['dependencies']=json.loads((BOARD/'vendor/dependencies-lock.json').read_text(encoding='utf-8'))
        try:report['head']=subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip()
        except Exception:report['head']='unavailable; source file hashes are authoritative'
    for case in ('L4-physical-USB-CDC','L4-WiFi-AP-DHCP-ACD','L4-real-power-cuts','L5-48k16-duplex-8hours','L5-latency-power-temperature'):
        report['checks'].append({'id':case,'status':'SKIP','reason':'Development board has not arrived; physical hardware/AP/host/fixture acceptance pending.'})
    report['completed_at_utc']=datetime.datetime.now(datetime.timezone.utc).isoformat()
    report['passed']=sum(c['status']=='PASS' for c in report['checks']);report['failed']=sum(c['status']=='FAIL' for c in report['checks']);report['skipped']=sum(c['status']=='SKIP' for c in report['checks'])
    report['software_passed']=bool(args.offline and not report['failed'])
    suite=ET.Element('testsuite',name='SoundConvertBoardWireless',tests=str(len(report['checks'])),failures=str(report['failed']),skipped=str(report['skipped']))
    for row in report['checks']:
        case=ET.SubElement(suite,'testcase',name=row['id'],time=str(row.get('duration_seconds',0)))
        if row['status']=='SKIP':ET.SubElement(case,'skipped',message=row['reason'])
        if row['status']=='FAIL':ET.SubElement(case,'failure',message='See '+row.get('log','source hashes'))
    ET.ElementTree(suite).write(output/'junit.xml',encoding='utf-8',xml_declaration=True)
    serialized=json.dumps(report,ensure_ascii=False,indent=2)
    latest.write_text(serialized,encoding='utf-8');(output/'result.json').write_text(serialized,encoding='utf-8')
    print(json.dumps({key:report[key] for key in ('software_passed','passed','failed','skipped','release_ready','run_directory')},ensure_ascii=False),flush=True)
    return 2 if args.hil else 1 if report['failed'] else 0

if __name__=='__main__':raise SystemExit(main())
