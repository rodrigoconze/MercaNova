import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    loadComponent: () => import('./catalog/product-list').then((m) => m.ProductList),
    title: 'Catálogo · MercaNova',
  },
  {
    path: 'products/:productId',
    loadComponent: () => import('./catalog/product-detail').then((m) => m.ProductDetail),
    title: 'Producto · MercaNova',
  },
  {
    path: 'cart',
    loadComponent: () => import('./cart/cart-page').then((m) => m.CartPage),
    title: 'Carrito · MercaNova',
  },
  {
    path: 'checkout',
    loadComponent: () => import('./checkout/checkout-page').then((m) => m.CheckoutPage),
    title: 'Finalizar compra · MercaNova',
  },
  {
    path: 'orders',
    loadComponent: () => import('./orders/order-list').then((m) => m.OrderList),
    title: 'Mis órdenes · MercaNova',
  },
  {
    path: 'orders/:orderNumber',
    loadComponent: () => import('./orders/order-detail').then((m) => m.OrderDetail),
    title: 'Orden · MercaNova',
  },
  { path: '**', redirectTo: '' },
];
