<?php

namespace App\Actions\Product;

use App\Models\Product;

class UpdateProductAction
{
    /**
     * @param Product $product
     * @param array $data
     * @return bool
     */
    public function execute(Product $product, array $data): bool
    {
        return $product->update($data);
    }
}
