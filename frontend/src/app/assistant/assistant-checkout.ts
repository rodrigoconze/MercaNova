import { CurrencyPipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, afterRenderEffect, computed, inject, output, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, ValidatorFn, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { lineIssueText } from '../cart/line-issue';
import { REFRESH_PREVIEW_CODES } from '../checkout/preview-refresh-codes';
import { CartStore } from '../core/api/cart.service';
import { CatalogService } from '../core/api/catalog.service';
import { CheckoutPreview, CheckoutRequest, FulfillmentMethod, Order } from '../core/api/checkout.models';
import { CheckoutService } from '../core/api/checkout.service';
import { ApiError, toApiError } from '../core/errors';
import { newUuid } from '../core/session';

const QUESTIONS = {
  fullName: { label: '¿Cuál es tu nombre y apellido?', type: 'text', autocomplete: 'name', max: 120, min: 2, path: 'customer.fullName' },
  email: { label: '¿Cuál es tu correo electrónico?', type: 'email', autocomplete: 'email', max: 254, min: 1, path: 'customer.email' },
  phone: { label: '¿Cuál es tu teléfono?', type: 'tel', autocomplete: 'tel', max: 30, min: 6, path: 'customer.phone' },
  street: { label: '¿A qué dirección enviamos tu pedido?', type: 'text', autocomplete: 'street-address', max: 200, min: 3, path: 'fulfillment.shippingAddress.street' },
  city: { label: '¿En qué ciudad? (opcional)', type: 'text', autocomplete: 'address-level2', max: 100, min: 0, path: 'fulfillment.shippingAddress.city' },
  department: { label: '¿En qué departamento? (opcional)', type: 'text', autocomplete: 'address-level1', max: 100, min: 0, path: 'fulfillment.shippingAddress.department' },
  notes: { label: '¿Querés dejar alguna indicación para la entrega? (opcional)', type: 'text', autocomplete: 'off', max: 500, min: 0, path: 'fulfillment.shippingAddress.notes' },
} as const;

type Field = keyof typeof QUESTIONS;
type Step = Field | 'method' | 'pickup' | 'preview' | 'review' | 'done';
const NEXT: Record<Field, Step> = {
  fullName: 'email', email: 'phone', phone: 'method', street: 'city',
  city: 'department', department: 'notes', notes: 'preview',
};
const PHONE = /^(?=(?:\D*\d){6})[\d\s+()-]{6,30}$/;

@Component({
  selector: 'app-assistant-checkout',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CurrencyPipe, RouterLink],
  templateUrl: './assistant-checkout.html',
})
export class AssistantCheckout {
  private readonly checkout = inject(CheckoutService);
  private readonly cart = inject(CartStore);
  private readonly destroyRef = inject(DestroyRef);
  private readonly answer = viewChild<ElementRef<HTMLInputElement>>('answer');
  private readonly values: Record<Field, string> = {
    fullName: '', email: '', phone: '', street: '', city: '', department: '', notes: '',
  };
  private method: FulfillmentMethod = 'SHIPPING';
  private pickupWarehouseId = '';
  private attemptKey: string | null = null;

  readonly finished = output<void>();
  readonly busyChanged = output<boolean>();
  protected readonly step = signal<Step>('fullName');
  protected readonly field = computed(() => {
    const step = this.step();
    return step in QUESTIONS ? QUESTIONS[step as Field] : null;
  });
  protected readonly value = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly preview = signal<CheckoutPreview | null>(null);
  protected readonly order = signal<Order | null>(null);
  protected readonly issueText = lineIssueText;
  protected readonly warehouses = inject(CatalogService).warehouses();
  protected readonly pickupWarehouses = computed(() =>
    this.warehouses.hasValue() ? this.warehouses.value().filter((warehouse) => warehouse.pickupEnabled) : [],
  );

  constructor() {
    afterRenderEffect({
      write: () => {
        this.step();
        this.answer()?.nativeElement.focus();
      },
    });
  }

  protected submit(event: Event, skip = false): void {
    event.preventDefault();
    const question = this.field();
    if (!question || this.busy()) {
      return;
    }
    const field = this.step() as Field;
    const value = skip && question.min === 0 ? '' : this.value().trim();
    if (value.length < question.min || value.length > question.max) {
      this.error.set(question.min > 0
        ? `Ingresá entre ${question.min} y ${question.max} caracteres.`
        : `Ingresá hasta ${question.max} caracteres.`);
      return;
    }
    const validator: ValidatorFn | null = field === 'email' ? Validators.email
      : field === 'phone' ? Validators.pattern(PHONE) : null;
    if (validator?.(new FormControl(value))) {
      this.error.set(field === 'email' ? 'Ingresá un correo válido, por ejemplo nombre@correo.com.'
        : 'Ingresá un teléfono válido con al menos 6 dígitos.');
      return;
    }

    this.values[field] = value;
    this.goTo(NEXT[field]);
    if (this.step() === 'preview') {
      this.loadPreview();
    }
  }

  protected chooseMethod(method: FulfillmentMethod): void {
    this.method = method;
    this.goTo(method === 'PICKUP' ? 'pickup' : 'street');
  }

  protected chooseWarehouse(warehouseId: string): void {
    this.pickupWarehouseId = warehouseId;
    this.goTo('preview');
    this.loadPreview();
  }

  protected goTo(step: Step): void {
    this.error.set('');
    this.step.set(step);
    this.value.set(step in QUESTIONS ? this.values[step as Field] : '');
  }

  protected loadPreview(notice = ''): void {
    if (this.busy()) {
      return;
    }
    const { fullName, email, phone, street, city, department, notes } = this.values;
    const request: CheckoutRequest = {
      customer: { fullName, email, phone },
      fulfillment: this.method === 'PICKUP'
        ? { method: 'PICKUP', pickupWarehouseId: this.pickupWarehouseId }
        : { method: 'SHIPPING', shippingAddress: { street, city: city || null, department: department || null, notes: notes || null } },
    };
    this.setBusy(true);
    this.error.set(notice);
    this.checkout.preview(request).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (preview) => {
        this.setBusy(false);
        this.attemptKey = null;
        this.preview.set(preview);
        this.step.set('review');
      },
      error: (error: unknown) => {
        this.setBusy(false);
        this.showApiError(toApiError(error));
      },
    });
  }

  protected confirm(): void {
    const preview = this.preview();
    if (!preview?.canConfirm || this.busy()) {
      return;
    }
    this.attemptKey ??= newUuid();
    this.setBusy(true);
    this.error.set('');
    this.checkout.confirm(preview.previewId, this.attemptKey).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (order) => {
        this.setBusy(false);
        this.attemptKey = null;
        this.cart.markEmptied();
        this.order.set(order);
        this.step.set('done');
        Object.keys(this.values).forEach((key) => { this.values[key as Field] = ''; });
        this.preview.set(null);
      },
      error: (error: unknown) => {
        this.setBusy(false);
        const problem = toApiError(error);
        if (problem.status > 0 && problem.status < 500) {
          this.attemptKey = null;
        }
        if (problem.code && REFRESH_PREVIEW_CODES.has(problem.code)) {
          this.preview.set(null);
          this.goTo('preview');
          this.loadPreview(problem.message);
        } else {
          this.showApiError(problem);
        }
      },
    });
  }

  private showApiError(problem: ApiError): void {
    const field = (Object.keys(QUESTIONS) as Field[]).find((key) => problem.fieldErrors[QUESTIONS[key].path]?.length);
    if (field) {
      this.goTo(field);
      this.error.set(problem.fieldErrors[QUESTIONS[field].path].join(' '));
      return;
    }
    if (problem.fieldErrors['fulfillment.pickupWarehouseId']?.length) {
      this.goTo('pickup');
    } else if (problem.fieldErrors['fulfillment.method']?.length) {
      this.goTo('method');
    }
    this.error.set([problem.message, problem.detail, ...Object.values(problem.fieldErrors).flat()].filter(Boolean).join(' '));
  }

  private setBusy(busy: boolean): void {
    this.busy.set(busy);
    this.busyChanged.emit(busy);
  }
}
