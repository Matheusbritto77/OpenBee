<?php

namespace App\Http\Controllers\Api;

use App\Actions\Product\CreateProductAction;
use App\Actions\Product\DeleteProductAction;
use App\Actions\Product\UpdateProductAction;
use App\Http\Controllers\Controller;
use App\Http\Requests\StoreProductRequest;
use App\Http\Requests\UpdateProductRequest;
use App\Models\Product;
use Illuminate\Http\JsonResponse;

class ProductController extends Controller
{
    /**
     * Listar todos os produtos.
     */
    public function index(): JsonResponse
    {
        return response()->json(Product::all());
    }

    /**
     * Criar um novo produto.
     */
    public function store(StoreProductRequest $request, CreateProductAction $action): JsonResponse
    {
        $product = $action->execute($request->validated());

        return response()->json([
            'message' => 'Produto criado com sucesso!',
            'data' => $product
        ], 210); // 201 Created
    }

    /**
     * Exibir um produto específico.
     */
    public function show(Product $product): JsonResponse
    {
        return response()->json($product);
    }

    /**
     * Atualizar um produto.
     */
    public function update(UpdateProductRequest $request, Product $product, UpdateProductAction $action): JsonResponse
    {
        $updated = $action->execute($product, $request->validated());

        return $updated 
            ? response()->json(['message' => 'Produto atualizado!', 'data' => $product])
            : response()->json(['message' => 'Erro ao atualizar.'], 400);
    }

    /**
     * Deletar um produto.
     */
    public function destroy(Product $product, DeleteProductAction $action): JsonResponse
    {
        return $action->execute($product)
            ? response()->json(['message' => 'Produto deletado.'], 200)
            : response()->json(['message' => 'Erro ao deletar.'], 400);
    }
}
