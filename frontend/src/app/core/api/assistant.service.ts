import { HttpClient, httpResource } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { AgentRun, AssistantReply, ChatMessage, ChatProvider, Conversation } from './assistant.models';

@Injectable({ providedIn: 'root' })
export class AssistantService {
  private readonly http = inject(HttpClient);

  createConversation() {
    return this.http.post<Conversation>('/api/conversations', {});
  }

  messages(conversationId: string) {
    return this.http.get<ChatMessage[]>(messagesUrl(conversationId));
  }

  sendMessage(conversationId: string, text: string, provider: ChatProvider, inputMode: 'text' | 'voice' = 'text') {
    return this.http.post<AssistantReply>(messagesUrl(conversationId), {
      text,
      inputMode,
      provider,
    });
  }

  run(runId: () => string | undefined) {
    return httpResource<AgentRun>(() => {
      const id = runId();
      return id ? `/api/agent-runs/${encodeURIComponent(id)}` : undefined;
    });
  }
}

function messagesUrl(conversationId: string): string {
  return `/api/conversations/${encodeURIComponent(conversationId)}/messages`;
}
