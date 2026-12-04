import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { AgentRun, AgentStep } from '../core/api/assistant.models';
import { AssistantService } from '../core/api/assistant.service';
import { toApiError } from '../core/errors';

@Component({
  selector: 'app-assistant-trace',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './assistant-trace.html',
})
export class AssistantTrace {
  private readonly api = inject(AssistantService);
  private readonly requested = signal(false);

  readonly runId = input.required<string>();
  protected readonly trace = this.api.run(() => (this.requested() ? this.runId() : undefined));
  protected readonly errorMessage = toApiError;

  protected readonly status: Record<NonNullable<AgentRun['status']>, string> = {
    completed: 'Completada',
    degraded: 'Degradada',
    failed: 'Fallida',
  };
  protected readonly stopReason: Record<NonNullable<AgentRun['stopReason']>, string> = {
    final_answer: 'Respuesta final',
    max_steps: 'Límite de pasos',
    repeated_tool_call: 'Herramienta repetida',
    timeout: 'Tiempo agotado',
    unrecoverable_error: 'Error no recuperable',
    invalid_output: 'Respuesta rechazada por validación',
  };
  protected readonly kind: Record<NonNullable<AgentStep['kind']>, string> = {
    llm: 'Consulta al modelo',
    tool: 'Herramienta',
    guardrail: 'Validación de respuesta',
    retry: 'Reintento',
    fallback: 'Modelo alternativo',
  };

  protected requestTrace(event: Event): void {
    if ((event.currentTarget as HTMLDetailsElement).open) {
      this.requested.set(true);
    }
  }
}
