import { Injectable } from '@angular/core';

const SAMPLE_RATE = 16_000;
const MAX_SECONDS = 60;

export interface VoiceRecording {
  stop(): void;
  wav: Promise<Blob>;
}

@Injectable({ providedIn: 'root' })
export class VoiceRecorder {
  get supported(): boolean {
    return (
      typeof navigator.mediaDevices?.getUserMedia === 'function' &&
      typeof MediaRecorder !== 'undefined' &&
      typeof OfflineAudioContext !== 'undefined'
    );
  }

  async start(signal: AbortSignal, onStopped: () => void): Promise<VoiceRecording> {
    const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
    const release = () => stream.getTracks().forEach((track) => track.stop());
    let recorder: MediaRecorder;
    try {
      signal.throwIfAborted();
      recorder = new MediaRecorder(stream);
      recorder.start();
    } catch (error) {
      release();
      throw error;
    }

    const stop = () => {
      if (recorder.state !== 'inactive') {
        recorder.stop();
      }
    };
    const wav = new Promise<Blob>((resolve, reject) => {
      const chunks: Blob[] = [];
      const timer = window.setTimeout(stop, MAX_SECONDS * 1000);
      const cleanup = () => {
        window.clearTimeout(timer);
        signal.removeEventListener('abort', abort);
        release();
      };
      const abort = () => {
        stop();
        cleanup();
        reject(signal.reason);
      };
      recorder.ondataavailable = ({ data }) => {
        if (data.size > 0) {
          chunks.push(data);
        }
      };
      recorder.onerror = () => {
        cleanup();
        reject(new Error('No se pudo grabar el audio.'));
      };
      recorder.onstop = async () => {
        cleanup();
        if (signal.aborted) {
          return;
        }
        onStopped();
        try {
          const audio = await new Blob(chunks).arrayBuffer();
          const decoded = await new OfflineAudioContext(1, 1, SAMPLE_RATE).decodeAudioData(audio);
          resolve(encodeWav(decoded));
        } catch (error) {
          reject(error);
        }
      };
      signal.addEventListener('abort', abort, { once: true });
    });

    return { stop, wav };
  }
}

export function encodeWav(audio: AudioBuffer): Blob {
  const channels = Array.from({ length: audio.numberOfChannels }, (_, index) =>
    audio.getChannelData(index),
  );
  const samples = Math.min(audio.length, SAMPLE_RATE * MAX_SECONDS);
  const dataBytes = samples * 2;
  const headerBytes = 44;
  const wav = new ArrayBuffer(headerBytes + dataBytes);
  const view = new DataView(wav);
  view.setUint32(0, 0x52494646); // RIFF
  view.setUint32(4, wav.byteLength - 8, true);
  view.setUint32(8, 0x57415645); // WAVE
  view.setUint32(12, 0x666d7420); // fmt
  view.setUint32(16, 16, true);
  view.setUint16(20, 1, true);
  view.setUint16(22, 1, true);
  view.setUint32(24, SAMPLE_RATE, true);
  view.setUint32(28, SAMPLE_RATE * 2, true);
  view.setUint16(32, 2, true);
  view.setUint16(34, 16, true);
  view.setUint32(36, 0x64617461); // data
  view.setUint32(40, dataBytes, true);
  for (let index = 0; index < samples; index++) {
    const mean = channels.reduce((sum, channel) => sum + channel[index], 0) / channels.length;
    const value = Math.max(-1, Math.min(1, mean));
    view.setInt16(headerBytes + index * 2, Math.round(value * (value < 0 ? 32768 : 32767)), true);
  }
  return new Blob([wav], { type: 'audio/wav' });
}
