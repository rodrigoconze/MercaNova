import { CurrencyPipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AssistantReply } from '../core/api/assistant.models';
import { StockBadge } from '../shared/stock-badge';
import { AssistantTrace } from './assistant-trace';

@Component({
  selector: 'app-assistant-response',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AssistantTrace, CurrencyPipe, RouterLink, StockBadge],
  templateUrl: './assistant-response.html',
})
export class AssistantResponse {
  readonly reply = input.required<AssistantReply>();
  readonly productOpened = output<void>();
  readonly commandsEnabled = input(false);
  readonly addProduct = output<string>();
  readonly addMore = output<void>();
  readonly startCheckout = output<void>();
  protected readonly canContinueCheckout = computed(() => {
    const { nextAction, cart } = this.reply();
    return nextAction === 'checkout' ||
      (nextAction === 'cart' && !!cart?.itemCount && cart.lines.length > 0 && cart.lines.every((line) => !line.issue));
  });

  private readonly productNames = computed(
    () => new Map(this.reply().products.map((product) => [product.productId, product.name])),
  );

  protected productName(id: string): string {
    return this.productNames().get(id) ?? id;
  }
}
