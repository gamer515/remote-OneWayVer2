
import fs from 'node:fs/promises';
import {pathToFileURL} from 'node:url';
const {FileBlob,PresentationFile}=await import(pathToFileURL('C:/Users/유영선/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/@oai/artifact-tool/dist/artifact_tool.mjs').href);
const path='C:/remote-OneWayVer2/oneway_link_check/';
const deck=await PresentationFile.importPptx(await FileBlob.load(path+'checked.pptx'));
const png=await deck.export({slide:deck.slides.items[8],format:'png',scale:.8});
await fs.writeFile(path+'slide-9.png',new Uint8Array(await png.arrayBuffer()));
