import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';

/** Respuesta de POST /api/voice/transcriptions. */
export interface Transcription {
  text: string;
  durationMs?: number;
}

@Injectable({ providedIn: 'root' })
export class VoiceService {
  private readonly http = inject(HttpClient);

  transcribe(wav: Blob) {
    const form = new FormData();
    form.append('audio', wav, 'consulta.wav');
    form.append('language', 'es');
    return this.http.post<Transcription>('/api/voice/transcriptions', form);
  }
}
