<?php

namespace App\Actions\Product;

use App\Models\Product;

class DeleteProductAction
{
    /**
     * @param Product $product
     * @return bool|null
     */
    public function execute(Product $product): ?bool
    {
        return $product->delete();
    }
}
