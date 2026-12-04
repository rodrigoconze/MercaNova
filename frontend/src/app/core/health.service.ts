import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

/** Respuesta de GET /api/health (schema Health del contrato). */
export interface Health {
  status: 'ok' | 'degraded';
  database: boolean;
  llmConfigured: boolean;
  llmProvider: string;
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
