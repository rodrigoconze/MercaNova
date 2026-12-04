import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ChatProvider } from './api/assistant.models';

/** Respuesta de GET /api/health (schema Health del contrato). */
export interface Health {
  status: 'ok' | 'degraded';
  database: boolean;
  llmConfigured: boolean;
  llmProvider: ChatProvider;
  chatProviders: ChatProvider[];
  voiceConfigured: boolean;
  productsIndexed: number;
  productsTotal: number;
}

@Injectable({ providedIn: 'root' })
export class HealthService {
  private readonly http = inject(HttpClient);

  get(): Observable<Health> {
    return this.http.get<Health>('/api/health');
  }
}
