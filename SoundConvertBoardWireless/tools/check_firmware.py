"""Strict static checks; never opens USB, a COM port, or a firmware drive."""
from pathlib import Path
import argparse, hashlib, json, struct, sys
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tests'))
from check_usb_descriptors import symbol_data, check as check_usb

BOARD = 'RP2350B-Plus-W'
MARKER = b'UAB_IMAGE:RP2350B-Plus-W:16MiB:V1'
START, LIMIT = 0x10000000, 0x10100000

def validate_uf2(raw, board_model):
    if board_model != BOARD:
        raise ValueError('Board model mismatch: this image is only for RP2350B-Plus-W')
    if not raw or len(raw) % 512:
        raise ValueError('UF2 size is invalid')
    pages, count, compatibility = {}, None, False
    for offset in range(0, len(raw), 512):
        b = raw[offset:offset+512]
        m0, m1, flags, address, size, index, total, family = struct.unpack_from('<8I', b)
        if (m0,m1,struct.unpack_from('<I',b,508)[0]) != (0x0a324655,0x9e5d5157,0x0ab16f30):
            raise ValueError('UF2 magic is invalid')
        if offset == 0 and family == 0xe48bff57 and flags == 0xa000 and address == 0x10ffff00 and size == 256 and index == 0 and total == 2 and b[32:288] == b'\xef'*256 and struct.unpack_from('<I',b,288)[0] == 0x9957e304 and not any(b[292:508]):
            compatibility = True
            continue  # RP2350-E10 ignore-only compatibility block; not writable application data.
        if flags != 0x2000 or family != 0xe48bff59 or size != 256 or not total or index >= total:
            raise ValueError('UF2 family/flags/payload/count is invalid')
        if address != START + 256 * index or address + size > LIMIT or index in pages:
            raise ValueError('UF2 crosses application bounds, contains holes/duplicates or touches config')
        if count is not None and total != count:
            raise ValueError('UF2 counts differ')
        count = total
        pages[index] = b[32:288]
    if count is None or len(pages) != count or set(pages) != set(range(count)):
        raise ValueError('UF2 blocks are missing')
    image = b''.join(pages[i] for i in range(count))
    if MARKER not in image:
        raise ValueError('Wireless board marker is absent; refusing cross-board image')
    return {'board_model':BOARD,'flash_bytes':16777216,'application_end_exclusive':hex(LIMIT),'image_end_exclusive':hex(START+len(image)),'payload_bytes':len(image),'compatibility_block':compatibility}

def descriptors(elf):
    device = symbol_data(elf, 'maintenance_device')
    assert len(device)==18 and struct.unpack_from('<HH',device,8)==(0xcafe,0x402c)
    config = symbol_data(elf,'maintenance_configuration')
    assert len(config)==int.from_bytes(config[2:4],'little')==75 and config[4]==2
    interfaces, endpoints, iad = [], [], []
    at = 0
    while at < len(config):
        n=config[at];assert n>=2 and at+n<=len(config)
        d=config[at:at+n]
        if d[1]==4: interfaces.append((d[2],d[5]))
        if d[1]==5: endpoints.append((d[2],d[3],int.from_bytes(d[4:6],'little')))
        if d[1]==11: iad.append((d[2],d[3]))
        at+=n
    assert interfaces==[(0,2),(1,10)] and iad==[(0,2)]
    assert endpoints==[(0x81,3,8),(0x02,2,64),(0x82,2,64)]
    return {'maintenance_pid':'CAFE:402C','audio_pid':'CAFE:402B','maintenance_descriptor_bytes':len(config),'cdc_endpoints':endpoints}

def main():
    p=argparse.ArgumentParser();p.add_argument('--image',type=Path);p.add_argument('--build',type=Path,default=Path(__file__).resolve().parents[1]/'build-wireless');p.add_argument('--board-model',default=BOARD);args=p.parse_args()
    if args.image:
        print(json.dumps(validate_uf2(args.image.read_bytes(),args.board_model)));return
    root=args.build;elf=root/'SoundConvertBoardWireless.elf';uf2=root/'SoundConvertBoardWireless.uf2'
    report=validate_uf2(uf2.read_bytes(),args.board_model)
    cache=(root/'CMakeCache.txt').read_text()
    usb_only=next(line.split('=',1)[1] for line in cache.splitlines() if line.startswith('UAB_USB_ONLY:BOOL='))
    if usb_only.upper() in ('0','OFF','FALSE','NO'):
        raw=uf2.read_bytes()
        pages=sorted((struct.unpack_from('<I',raw,i+20)[0], raw[i+32:i+288]) for i in range(0,len(raw),512)
                     if struct.unpack_from('<I',raw,i+28)[0]==0xe48bff59)
        image=b''.join(page for _,page in pages)
        package=(root/'SoundConvertBoardWireless.scfw').read_bytes()
        assert package[:8]==b'SCF1WIFI' and struct.unpack_from('<I',package,8)[0]==len(image)
        assert image==package[112:] and hashlib.sha256(image).digest()==package[16:48], 'OTA and USB image differ'
        partition=(root/'SoundConvertBoardWireless-partitions.uf2').read_bytes()
        assert hashlib.sha256(partition).hexdigest()=='3c59ee944260cf352b4c3952e041a3a511a7c9db99ae2085b61693451561e97d', 'Partition table differs from desktop bootstrap allowlist'
        report['ota']={'image_bytes':len(image),'sha256':hashlib.sha256(package).hexdigest(),'slot_bytes':LIMIT-START}
    check_usb(elf)
    report.update(descriptors(elf.read_bytes()))
    text=(root/'SoundConvertBoardWireless.elf.map').read_text(encoding='utf-8')
    assert any(line.startswith('FLASH ') and int(line.split()[2],16) == LIMIT-START for line in text.splitlines()), 'Linker FLASH length mismatch'
    for name in ('SoundConvertBoardWireless.elf','SoundConvertBoardWireless.uf2'):
        raw=(root/name).read_bytes();report[name]={'bytes':len(raw),'sha256':hashlib.sha256(raw).hexdigest()}
    manifest={'board_model':BOARD,'flash_bytes':16777216,'sha256':hashlib.sha256(uf2.read_bytes()).hexdigest(),'hardware_validation':'PENDING','release_ready':False}
    Path(str(uf2)+'.manifest.json').write_text(json.dumps(manifest,indent=2),encoding='utf-8')
    report['scope']='Static build/ELF/UF2 only; not flashing or hardware acceptance'
    (root/'firmware-validation.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps(report,ensure_ascii=False))

if __name__=='__main__':main()
