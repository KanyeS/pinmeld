import path from "node:path";
import { addMusic } from "./assemble.ts";

/** Puts a music track under an already recorded video: node showcase/music.ts <video.mp4> <music.mp3> [output.mp4] */
const [video, music, output] = process.argv.slice(2);
if (!video || !music) {
  process.stderr.write("usage: node showcase/music.ts <video.mp4> <music.mp3> [output.mp4]\n");
  process.exit(2);
}
const out = output ?? video.replace(/\.mp4$/, "-music.mp4");
await addMusic(path.resolve(video), path.resolve(music), path.resolve(out));
process.stdout.write(`Done: ${out}\n`);
